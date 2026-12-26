using VoiceCtrl.Core.Online;
using VoiceCtrl.Core.Setup;

namespace VoiceCtrl.Core.Bridge;

// The setup.* contracts (spec §7 Setup). Only the Setup window registers them.

/// <summary>What the Setup page needs beyond the <c>app.ready</c> snapshot.</summary>
/// <param name="Hotkey">The Hotkey's name as the key chips show it, e.g. "Ctrl".</param>
/// <param name="CleanupBytes">The Smart cleanup model's download, for the line that says how big it is.</param>
/// <param name="CleanedSeconds">About how long a short Dictation takes here when Smart cleanup tidies
/// it, before anything is downloaded (4.1 · 43); see <see cref="SetupFlow.CleanedSeconds"/>.</param>
/// <param name="SuggestOnline">This PC is too slow for Offline cleanup in about 4 s, so the Online card
/// is suggested; Offline stays preselected (4.1 · 82); see <see cref="SetupFlow.SuggestsOnline"/>.</param>
public sealed record SetupSnapshot(
    string Hotkey, bool StartWithWindows, ModelDownloadStatus Model, long CleanupBytes, int CleanedSeconds, bool SuggestOnline = false);

[BridgeCommand("setup.state", Result = typeof(SetupSnapshot))]
public sealed record GetSetupState;

public sealed record KeyCheckResult(SetupKeyCheck Check);

/// <summary>Checks a provider's key against its real service (ticket 60). The page can't: its CSP
/// allows no network. <see cref="BaseUrl"/> and <see cref="Model"/> are Other's, ignored otherwise.</summary>
[BridgeCommand("setup.checkKey", Result = typeof(KeyCheckResult))]
public sealed record CheckKey(string Key, OnlineProvider Provider, string? BaseUrl = null, string? Model = null);

/// <summary>Starts or resumes the English model download; progress arrives as <c>setup.model</c>.</summary>
[BridgeCommand("setup.downloadModel")]
public sealed record DownloadModel;

/// <summary>Stops the download quietly (Back or Skip). What is on disk stays for a resume.</summary>
[BridgeCommand("setup.stopDownload")]
public sealed record StopModelDownload;

/// <summary>Open VoiceCtrl: saves the choices, applies Start with Windows, closes Setup and opens
/// the Hub on Dictations. <see cref="ApiKey"/> is null when the key was skipped; <see cref="BaseUrl"/>
/// and <see cref="Model"/> are Other's. <see cref="Level"/> is How polished (verbatim, light, standard
/// or aggressive), chosen on the Offline step; null leaves it as it is (4.1 · 43).</summary>
[BridgeCommand("setup.finish")]
public sealed record FinishSetup(
    SetupListening Listening, string? ApiKey, bool StartWithWindows, bool SmartCleanup,
    OnlineProvider Provider, string? BaseUrl = null, string? Model = null, string? Level = null);

[BridgeEvent("setup.model")]
public sealed record ModelDownloadChanged(ModelDownloadStatus Status);

/// <summary>Setup's try is on screen (4.1 · 25): saves how the user chose to listen, so a Dictation
/// runs as chosen, and sends its text back as <c>setup.tried</c> instead of pasting it.</summary>
[BridgeCommand("setup.startTry")]
public sealed record StartTry(
    SetupListening Listening, string? ApiKey, OnlineProvider Provider, string? BaseUrl = null, string? Model = null);

/// <summary>The try left the screen: Dictations paste again.</summary>
[BridgeCommand("setup.stopTry")]
public sealed record StopTry;

/// <summary>A Dictation made during the try, as it would have been pasted.</summary>
[BridgeEvent("setup.tried")]
public sealed record SetupTried(string Text);
