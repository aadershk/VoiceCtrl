namespace VoiceCtrl.Core.Injection;

public enum InjectionResult
{
    Injected,
    ClipboardOnlyElevatedTarget,

    /// <summary>
    /// The focus is known not to take text (the desktop, a button, a read-only field), so Ctrl+V
    /// would land nowhere. The text is on the clipboard, left in place like the elevated case, and
    /// the caller says "Select a textbox first" instead of "Pasted".
    /// </summary>
    ClipboardOnlyNoTextBox,

    /// <summary>
    /// Neither the paste nor the clipboard write got through, most often because another process
    /// held the clipboard open for longer than the retries allowed. The text is not lost: the
    /// caller keeps it and the tray's "Copy last transcription" can put it back.
    /// </summary>
    Failed,

    /// <summary>
    /// Ctrl+V was sent, but the box read back afterwards does not hold the text (gap B4: no more
    /// "Pasted" after a silent miss). The text is left on the clipboard and kept for Paste Again, and
    /// Press Enter is not sent. Only reported where the box can be read; elsewhere a sent paste
    /// counts as <see cref="Injected"/>, as before.
    /// </summary>
    NotLanded,
}

public interface ITextInjector
{
    /// <summary>
    /// Places <paramref name="text"/> on the clipboard and, unless the foreground window belongs
    /// to a more-elevated process (UIPI would silently swallow synthetic input into it), simulates
    /// Ctrl+V to paste it at the current cursor, then restores the prior clipboard contents.
    /// When the target is elevated, returns <see cref="InjectionResult.ClipboardOnlyElevatedTarget"/>
    /// without simulating paste or restoring the clipboard, so the caller can prompt for a manual
    /// Ctrl+V (real hardware input isn't blocked by UIPI, only synthetic input is) with the text
    /// still in place to paste. The paste fits where it lands (ticket 18, <see cref="PastePlan"/>): a
    /// terminal gets a long text in pieces, other boxes get one space where it joins their text, and
    /// a list in a rich-text app goes in as real bullets.
    /// </summary>
    Task<InjectionResult> InjectAsync(string text);

    /// <summary>Press Enter: one Enter key press into the foreground window, after a paste that
    /// landed.</summary>
    void PressEnter();
}
