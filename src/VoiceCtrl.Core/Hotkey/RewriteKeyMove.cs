using VoiceCtrl.Core.Config;

namespace VoiceCtrl.Core.Hotkey;

/// <summary>
/// 4.1 moved the default Rewrite key from Left Ctrl + Left Shift to Win + Alt (owner, 4.1 · 43).
/// Anyone who never chose their own keys moves with it, since a key never stored reads as the
/// default. A 4.0 install among them is told once: the first time they hold the old keys, the pill
/// names the new ones (<see cref="HotkeySettings.TellRewriteKeyMoved"/>). A new install never knew
/// the old keys, so it is told nothing.
/// </summary>
public static class RewriteKeyMove
{
    /// <summary>The first version with the new default.</summary>
    private static readonly Version MovedIn = new(4, 1);

    /// <summary>Marks a 4.0 install on the old default for the one-time hint. Runs at start, before
    /// <see cref="AppSection.LastRunVersion"/> moves on to this version.</summary>
    public static void Apply(SettingsStore settings)
    {
        if (ShouldTell(settings.Current.Dictation.Hotkeys, settings.Current.App.LastRunVersion))
        {
            settings.Update(s => s with
            {
                Dictation = s.Dictation with { Hotkeys = s.Dictation.Hotkeys with { TellRewriteKeyMoved = true } },
            });
        }
    }

    /// <summary>True for an install last run before 4.1 that still has the default Rewrite key on.</summary>
    public static bool ShouldTell(HotkeySettings hotkeys, string? lastRunVersion) =>
        !hotkeys.TellRewriteKeyMoved
        && hotkeys.RewriteEnabled
        && hotkeys.RewriteVks is null
        && lastRunVersion is not null
        && Version.TryParse(lastRunVersion.Split('-', '+')[0], out Version? last)
        && last < MovedIn;
}
