namespace VoiceCtrl.Core.Transcription;

/// <summary>The Cleanup Levels, by the names settings.json and Profiles store. People see them as
/// How polished: As said (<c>verbatim</c>), Light, Clean (<c>standard</c>) and Polished
/// (<c>aggressive</c>) (4.1 · 43).</summary>
public static class CleanupLevels
{
    public const string Verbatim = "verbatim";
    public const string Light = "light";
    public const string Standard = "standard";
    public const string Aggressive = "aggressive";

    public static IReadOnlyList<string> All { get; } = [Verbatim, Light, Standard, Aggressive];

    public static bool IsValid(string? level) => level is not null && All.Contains(level, StringComparer.Ordinal);
}

internal static class CleanupLevelMapper
{
    private static readonly Dictionary<string, string> Instructions = new(StringComparer.OrdinalIgnoreCase)
    {
        ["verbatim"] = "Transcribe word for word. Keep every word the speaker said, including filler " +
            "words (\"um\", \"uh\"), repeats and false starts, and change nothing except adding " +
            "punctuation and capitalization. This wins over rule 3: keep retracted content as spoken.",
        ["light"] = "Remove clear filler words/disfluencies (\"um\", \"uh\", false starts) and fix " +
            "only obvious transcription errors. Keep the speaker's original phrasing and sentence " +
            "structure. Do not rephrase or restructure sentences that are already grammatical.",
        ["standard"] = "Remove filler words/disfluencies (\"um\", \"uh\", filler \"like\", false " +
            "starts, repeated words), then fix grammar, punctuation, and capitalization so it reads naturally: " +
            "the wrong tense or verb form, agreement (\"we needs\" is \"we need\"), pronoun case (\"me and him " +
            "went\" is \"he and I went\") and a missing small word (\"I going\" is \"I am going\"). Keep every " +
            "other word as said, in its spelling. Write casual forms (\"ain't got\", \"gonna\") in standard English unless the " +
            "notes say to keep casual words.",
        ["aggressive"] = "Do everything in standard cleanup, and additionally restructure sentences " +
            "and tighten wordy phrasing for clarity and concision. Never add information or change " +
            "the speaker's actual meaning. Rule 3 always wins if these ever conflict.",
    };

    public static string Resolve(string level) =>
        Instructions.TryGetValue(level, out string? instruction) ? instruction : Instructions["standard"];
}
