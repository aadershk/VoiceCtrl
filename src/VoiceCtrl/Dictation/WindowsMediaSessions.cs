using VoiceCtrl.Core.Audio;
using VoiceCtrl.Core.Logging;
using Windows.Foundation;
using Windows.Media.Control;

namespace VoiceCtrl.Dictation;

/// <summary>
/// <see cref="IMediaSessions"/> over Windows' media controls (the media flyout), which reach
/// Spotify, browsers playing audio or video, and Media Player (4.1 · 26). Apps outside them, such
/// as calls and games, are only lowered. Called only from the Mute Other Audio queue.
/// </summary>
internal sealed class WindowsMediaSessions : IMediaSessions
{
    // An app that doesn't answer must not hold up the queue the next Restore waits in.
    private static readonly TimeSpan AnswerWait = TimeSpan.FromSeconds(1);

    // Kept as objects, not app ids: two sessions of one app (browser profiles) are told apart.
    private readonly Dictionary<string, GlobalSystemMediaTransportControlsSession> _paused = [];

    private GlobalSystemMediaTransportControlsSessionManager? _manager;

    public IReadOnlyList<string> PausePlaying()
    {
        _paused.Clear();
        foreach (GlobalSystemMediaTransportControlsSession session in Manager().GetSessions())
        {
            // One that answers late still counts: if its pause lands after all, it gets its play.
            if (PlayingApp(session) is { } app && Ask(app, session.TryPauseAsync) is not false)
            {
                _paused[$"{app}#{_paused.Count}"] = session;
            }
        }

        if (_paused.Count > 0)
        {
            SimpleFileLogger.LogInfo($"Mute Other Audio: paused {string.Join(", ", _paused.Keys)}");
        }

        return [.. _paused.Keys];
    }

    public void Play(IReadOnlyList<string> sessions)
    {
        foreach (string id in sessions)
        {
            if (_paused.Remove(id, out GlobalSystemMediaTransportControlsSession? session))
            {
                Ask(id, session.TryPlayAsync);
            }
        }

        SimpleFileLogger.LogInfo($"Mute Other Audio: played again {string.Join(", ", sessions)}");
    }

    private GlobalSystemMediaTransportControlsSessionManager Manager() =>
        _manager ??= GlobalSystemMediaTransportControlsSessionManager.RequestAsync().AsTask().WaitAsync(AnswerWait).GetAwaiter().GetResult();

    /// <summary>The app id of a session that is playing; null otherwise. A session whose app is
    /// closing throws, and is skipped so the others still pause.</summary>
    private static string? PlayingApp(GlobalSystemMediaTransportControlsSession session)
    {
        try
        {
            return session.GetPlaybackInfo()?.PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing
                ? session.SourceAppUserModelId
                : null;
        }
        catch (Exception ex)
        {
            SimpleFileLogger.LogError("Mute Other Audio: reading a media session", ex);
            return null;
        }
    }

    /// <summary>The app's answer: null when it didn't answer in time, false when it refused or
    /// has closed (its session then throws).</summary>
    private static bool? Ask(string app, Func<IAsyncOperation<bool>> request)
    {
        try
        {
            Task<bool> answer = request().AsTask();
            return answer.Wait(AnswerWait) ? answer.Result : null;
        }
        catch (Exception ex)
        {
            SimpleFileLogger.LogError($"Mute Other Audio: {app}", ex);
            return false;
        }
    }
}
