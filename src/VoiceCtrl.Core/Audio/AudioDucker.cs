using System.IO;
using System.Text.Json;
using VoiceCtrl.Core.Config;
using VoiceCtrl.Core.Dictation;
using VoiceCtrl.Core.Logging;

namespace VoiceCtrl.Core.Audio;

/// <summary>One app's audio session on a playback device, and its volume (0..1).</summary>
/// <param name="Id">Stable while the session exists, and across a restart of VoiceCtrl (not of the
/// app playing).</param>
public sealed record AudioSessionLevel(string Id, int ProcessId, float Volume);

/// <summary>The per-app volumes Windows keeps (the Volume mixer). Implemented over Core Audio in
/// <see cref="CoreAudioSessionMixer"/>, and faked in tests.</summary>
public interface IAudioSessionMixer
{
    /// <summary>Every audio session on every active playback device, now.</summary>
    IReadOnlyList<AudioSessionLevel> Sessions();

    /// <summary>Sets each named session's volume. Sessions that have gone are skipped.</summary>
    void SetVolumes(IReadOnlyDictionary<string, float> volumes);
}

/// <summary>Windows' media controls (the media flyout): the apps that can be paused and played
/// from outside, such as Spotify or a browser playing a video. Implemented over
/// <c>Windows.Media.Control</c> in the app, and faked in tests.</summary>
public interface IMediaSessions
{
    /// <summary>Pauses every session that is playing, and returns the ones that took the pause.</summary>
    IReadOnlyList<string> PausePlaying();

    /// <summary>Plays the named sessions again. Sessions that have gone are skipped.</summary>
    void Play(IReadOnlyList<string> sessions);
}

/// <summary>
/// Mute Other Audio (CONTEXT; spec §5.3). While a Dictation records, music and videos that
/// Windows' media controls reach pause and play again afterwards (4.1 · 26), and every other app's
/// audio drops to <see cref="DuckedLevel"/>, then comes back. The levels are written to
/// <c>ducking.json</c> before anything changes, so if VoiceCtrl dies mid-Dictation the next start
/// finds the file and puts them back (<see cref="RestoreAfterCrash"/>). A pause is not saved: media
/// left paused by a crash is merely paused.
/// <para>
/// Never throws: a Dictation must go ahead even if Windows' audio service is restarting. Not
/// thread-safe; the host runs every call on one queue.
/// </para>
/// </summary>
public sealed class AudioDucker(IAudioSessionMixer mixer, IMediaSessions media, string stateFile, int ownProcessId, Func<bool> enabled) : IAudioDucker
{
    /// <summary>Other apps go down to this level: quiet enough not to cover the speaker or be
    /// picked up by the microphone, loud enough to follow a call. An app already at or below it is
    /// left alone (owner, 4.1 · 26).</summary>
    public const float DuckedLevel = 0.2f;

    // Floats read back from Windows aren't bit-exact; a level within this of the one set counts
    // as untouched by the user.
    private const float SameLevel = 0.01f;

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private DuckedSessions? _ducked;
    private bool _active;
    private IReadOnlyList<string> _paused = [];

    /// <summary>Mute Other Audio as the host builds it: the real mixer, the file under the data root.</summary>
    public static AudioDucker CreateDefault(IMediaSessions media, Func<bool> enabled) =>
        new(new CoreAudioSessionMixer(), media, Path.Combine(UserDataPaths.Root, "ducking.json"), Environment.ProcessId, enabled);

    public void Duck()
    {
        // A second Duck without a Restore would save already-lowered levels as the ones to go back to.
        if (_active || !enabled())
        {
            return;
        }

        _active = true;
        Lower();

        // After the levels: lowering is instant, a pause takes the app a moment.
        try
        {
            _paused = media.PausePlaying();
        }
        catch (Exception ex)
        {
            SimpleFileLogger.LogError("Mute Other Audio: pausing media", ex);
        }
    }

    /// <summary>Puts back what <see cref="Duck"/> lowered and plays what it paused, whether or not
    /// the setting is still on.</summary>
    public void Restore()
    {
        if (!_active)
        {
            return;
        }

        _active = false;
        if (_ducked is { } ducked)
        {
            _ducked = null;
            RestoreFrom(ducked);
        }

        // After the levels, so nothing plays again at the lowered level.
        IReadOnlyList<string> paused = _paused;
        _paused = [];
        if (paused.Count == 0)
        {
            return;
        }

        try
        {
            media.Play(paused);
        }
        catch (Exception ex)
        {
            SimpleFileLogger.LogError("Mute Other Audio: playing media again", ex);
        }
    }

    private void Lower()
    {
        try
        {
            List<DuckedSession> sessions = mixer.Sessions()
                .Where(s => s.ProcessId != ownProcessId && s.Volume > DuckedLevel)
                .Select(s => new DuckedSession(s.Id, s.Volume, DuckedLevel))
                .ToList();
            if (sessions.Count == 0)
            {
                return;
            }

            var ducked = new DuckedSessions(sessions);

            // Saved first: if VoiceCtrl dies after this, the next start can put the levels back.
            AtomicFile.WriteAllBytes(stateFile, JsonSerializer.SerializeToUtf8Bytes(ducked, Json));
            _ducked = ducked;
            mixer.SetVolumes(sessions.ToDictionary(s => s.Id, s => s.Ducked));
        }
        catch (Exception ex)
        {
            SimpleFileLogger.LogError("Mute Other Audio", ex);
        }
    }

    /// <summary>Call once at start, before any Dictation: a <c>ducking.json</c> left behind means
    /// the last run died while other apps were lowered.</summary>
    public void RestoreAfterCrash()
    {
        if (!File.Exists(stateFile))
        {
            return;
        }

        DuckedSessions? left = null;
        try
        {
            left = JsonSerializer.Deserialize<DuckedSessions>(File.ReadAllBytes(stateFile), Json);
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            SimpleFileLogger.LogError("Mute Other Audio: leftover levels", ex);
        }

        SimpleFileLogger.LogInfo("Mute Other Audio: putting levels back after an unfinished run");
        if (left is { Sessions: not null })
        {
            RestoreFrom(left);
        }
        else
        {
            DeleteStateFile();
        }
    }

    private void RestoreFrom(DuckedSessions ducked)
    {
        try
        {
            Dictionary<string, float> now = mixer.Sessions().ToDictionary(s => s.Id, s => s.Volume);

            // A level that no longer matches what was set was changed by the user meanwhile: theirs wins.
            Dictionary<string, float> back = ducked.Sessions
                .Where(s => now.TryGetValue(s.Id, out float level) && Math.Abs(level - s.Ducked) <= SameLevel)
                .ToDictionary(s => s.Id, s => s.Volume);
            if (back.Count > 0)
            {
                mixer.SetVolumes(back);
            }
        }
        catch (Exception ex)
        {
            // Kept on disk: the next start tries again.
            SimpleFileLogger.LogError("Mute Other Audio", ex);
            return;
        }

        DeleteStateFile();
    }

    private void DeleteStateFile()
    {
        try
        {
            File.Delete(stateFile);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            SimpleFileLogger.LogError("Mute Other Audio", ex);
        }
    }

    /// <summary>ducking.json: each lowered session, its level before, and the level set.</summary>
    private sealed record DuckedSessions(IReadOnlyList<DuckedSession> Sessions);

    private sealed record DuckedSession(string Id, float Volume, float Ducked);
}
