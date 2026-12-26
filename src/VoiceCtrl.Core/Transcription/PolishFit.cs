using VoiceCtrl.Core.Config;
using VoiceCtrl.Core.Updates;

namespace VoiceCtrl.Core.Transcription;

/// <summary>The heaviest How polished this PC handles in time, from its measured cleanup speed.</summary>
public enum PcFit
{
    /// <summary>Every level, Polished included: more than 16 GB of memory and fast enough.</summary>
    Polished,

    /// <summary>Polished is slower than this PC suits; Clean is recommended.</summary>
    Clean,

    /// <summary>Even Clean misses about 4 s here: Online is suggested once.</summary>
    Online,
}

/// <summary>
/// Fits How polished to this PC (owner, 4.1 · 76; built in 4.1 · 82). Setup always picks Clean, so
/// Clean is the recommended level; Polished cleans every Dictation, so a PC it doesn't suit is moved
/// to Clean after an update, and the setting warns when Polished is picked there again.
/// <para>
/// Polished suits only a PC with more than 16 GB of memory (owner, 4.1 · 82: a Typical laptop is a
/// Clean PC) that is also fast enough. Speed reads the speed check's estimate for a typical Dictation
/// (30 words, about 12 s of speech), which errs long on purpose (it is also the cleanup's time limit):
/// 6.7 s on 4.1 · 75's emulated Typical laptop, 5.5 s on the owner's 24 GB PC, while real short
/// Dictations on the laptop paste in 2.4 s or less. Polished fits while the estimate stays within its
/// 8 s wait (writing faster than ~7.5 tokens a second). Past 10 s (a 2-core PC, ~6 tokens a second or
/// less) even Clean's tidy misses ~4 s, and Online is suggested.
/// </para>
/// </summary>
public static class PolishFit
{
    /// <summary>Polished needs more memory than a Typical laptop's 16 GB (owner, 4.1 · 82).</summary>
    private const int TypicalLaptopGigabytes = 16;

    /// <summary>A typical Dictation's length for the fit: about 12 s of speech.</summary>
    private const int TypicalWords = 30;

    /// <summary>Polished may take longer (owner, 4.1 · 76): its long wait.</summary>
    private static readonly TimeSpan PolishedFits = CleanupTiming.PolishedLongWait;

    /// <summary>Past this estimate a Clean tidy takes ~6 s in practice, half again the ~4 s target.</summary>
    private static readonly TimeSpan CleanFits = TimeSpan.FromSeconds(10);

    /// <summary>The Updated card's line (owner's words, 4.1 · 76). Clean is the only level moved to.</summary>
    public const string MovedNote = "We moved you to Clean so dictation stays fast on this PC.";

    /// <summary>The heaviest level this PC suits. Until its speed is measured, memory alone decides.</summary>
    public static PcFit For(CleanupSpeed? speed, int memoryGigabytes)
    {
        TimeSpan? estimate = speed?.EstimateCleanup(TypicalWords);
        if (estimate > CleanFits)
        {
            return PcFit.Online;
        }

        return memoryGigabytes <= TypicalLaptopGigabytes || estimate > PolishedFits ? PcFit.Clean : PcFit.Polished;
    }

    /// <summary>True when <paramref name="level"/> is heavier than this PC suits: the setting's warning.</summary>
    public static bool TooSlow(string? level, CleanupSpeed? speed, int memoryGigabytes) =>
        level == CleanupLevels.Aggressive && For(speed, memoryGigabytes) != PcFit.Polished;

    /// <summary>
    /// The settings after a speed check of Standard finished: when an update asked for a fit
    /// (<see cref="TranscriptionSection.FitDue"/>), a too-heavy level moves to Clean and the Updated card
    /// says so. Done once per update, so a level picked again afterwards stays until the next update.
    /// With no Updated card left to say so, or in Online mode (the level doesn't run here), nothing moves.
    /// Also called at the start after an update with no <paramref name="speed"/> yet: a PC whose memory
    /// already settles it is moved then, and the others wait for the speed check.
    /// </summary>
    public static UserSettings AfterSpeedCheck(UserSettings settings, CleanupSpeed? speed, int memoryGigabytes)
    {
        TranscriptionSection t = settings.Transcription;
        if (!t.FitDue || (speed is null && !TooSlow(t.DefaultCleanup, null, memoryGigabytes)))
        {
            return settings;
        }

        UserSettings done = settings with { Transcription = t with { FitDue = false } };
        bool move = TooSlow(t.DefaultCleanup, speed, memoryGigabytes) && t.Mode != TranscriptionModePreference.Online
                    && settings.App.UpdateCard is not null;
        if (!move)
        {
            return done;
        }

        string? earlier = settings.App.UpdateCard!.Note;
        return done with
        {
            Transcription = done.Transcription with { DefaultCleanup = CleanupLevels.Standard },
            App = UpdateCard.WithNote(settings.App, earlier is null ? MovedNote : $"{earlier} {MovedNote}"),
        };
    }

    /// <summary>An update was installed: measure this PC again and fit the level to it afterwards.</summary>
    public static TranscriptionSection AfterUpdate(TranscriptionSection transcription) =>
        transcription with { FitDue = true, SmartCleanupSpeed = null };
}
