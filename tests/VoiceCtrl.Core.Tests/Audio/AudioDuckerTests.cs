using System.Text.Json;
using VoiceCtrl.Core.Audio;

namespace VoiceCtrl.Core.Tests.Audio;

/// <summary>Mute Other Audio (CONTEXT; spec §5.3): while recording, playing media pauses and other
/// apps go down to 20%, and both come back afterwards; levels even after a crash.</summary>
public sealed class AudioDuckerTests : IDisposable
{
    private const int OwnProcess = 100;

    private readonly string _folder = Directory.CreateTempSubdirectory("voicectrl-ducking-").FullName;
    private readonly List<string> _calls = [];
    private readonly FakeMixer _mixer;
    private readonly FakeMedia _media;
    private bool _enabled = true;

    public AudioDuckerTests()
    {
        _mixer = new FakeMixer(_calls);
        _media = new FakeMedia(_calls);
    }

    private string StateFile => Path.Combine(_folder, "ducking.json");

    private AudioDucker NewDucker() => new(_mixer, _media, StateFile, OwnProcess, () => _enabled);

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    [Fact]
    public void Duck_LowersEveryOtherApp_To20Percent()
    {
        _mixer.Add("spotify", processId: 1, volume: 1.0f);
        _mixer.Add("chrome", processId: 2, volume: 0.5f);
        _mixer.Add("voicectrl", processId: OwnProcess, volume: 1.0f);

        NewDucker().Duck();

        Assert.Equal(0.2f, _mixer.Volume("spotify"), 3);
        Assert.Equal(0.2f, _mixer.Volume("chrome"), 3);
        Assert.Equal(1.0f, _mixer.Volume("voicectrl"), 3);
    }

    [Fact]
    public void Duck_LeavesAnAppAlreadyAtOrBelow20Percent_AsItIs()
    {
        _mixer.Add("quiet", processId: 1, volume: 0.1f);
        _mixer.Add("edge", processId: 2, volume: 0.2f);
        _mixer.Add("loud", processId: 3, volume: 0.9f);
        AudioDucker ducker = NewDucker();

        ducker.Duck();

        Assert.Equal(0.1f, _mixer.Volume("quiet"), 3);
        Assert.Equal(0.2f, _mixer.Volume("edge"), 3);
        Assert.DoesNotContain("quiet", File.ReadAllText(StateFile));

        ducker.Restore();

        Assert.Equal(0.1f, _mixer.Volume("quiet"), 3);
        Assert.Equal(0.9f, _mixer.Volume("loud"), 3);
    }

    [Fact]
    public void Duck_PausesPlayingMedia_AndRestorePlaysItAgain()
    {
        _media.Playing.AddRange(["Spotify.exe", "MSEdge"]);
        AudioDucker ducker = NewDucker();

        ducker.Duck();

        Assert.Empty(_media.Playing);
        Assert.Equal(["Spotify.exe", "MSEdge"], _media.Paused);

        ducker.Restore();

        Assert.Equal(["Spotify.exe", "MSEdge"], _media.Playing);
    }

    [Fact]
    public void Restore_PutsTheLevelsBack_BeforePlayingMedia()
    {
        _mixer.Add("spotify", processId: 1, volume: 0.8f);
        _media.Playing.Add("Spotify.exe");
        AudioDucker ducker = NewDucker();

        ducker.Duck();
        ducker.Restore();

        Assert.Equal(["set", "pause", "set", "play"], _calls);
    }

    [Fact]
    public void NothingPaused_PlaysNothing()
    {
        _mixer.Add("spotify", processId: 1, volume: 0.8f);
        AudioDucker ducker = NewDucker();

        ducker.Duck();
        ducker.Restore();

        Assert.DoesNotContain("play", _calls);
    }

    [Fact]
    public void ARestoreWithoutADuck_TouchesNothing()
    {
        _mixer.Add("spotify", processId: 1, volume: 0.8f);

        NewDucker().Restore();

        Assert.Empty(_calls);
    }

    [Fact]
    public void MediaControlsThatFail_NeverStopADictation_AndTheLevelsStillComeBack()
    {
        _mixer.Add("spotify", processId: 1, volume: 0.8f);
        _media.Playing.Add("Spotify.exe");
        _media.Throws = new InvalidOperationException("media service gone");
        AudioDucker ducker = NewDucker();

        ducker.Duck();
        Assert.Equal(0.2f, _mixer.Volume("spotify"), 3);
        ducker.Restore();

        Assert.Equal(0.8f, _mixer.Volume("spotify"), 3);
    }

    [Fact]
    public void Restore_PutsEveryLevelBack_AndLeavesNoFile()
    {
        _mixer.Add("spotify", processId: 1, volume: 0.8f);
        _mixer.Add("chrome", processId: 2, volume: 0.5f);
        AudioDucker ducker = NewDucker();

        ducker.Duck();
        ducker.Restore();

        Assert.Equal(0.8f, _mixer.Volume("spotify"), 3);
        Assert.Equal(0.5f, _mixer.Volume("chrome"), 3);
        Assert.False(File.Exists(StateFile));
    }

    [Fact]
    public void Duck_SavesTheLevels_BeforeChangingAny()
    {
        _mixer.Add("spotify", processId: 1, volume: 0.8f);
        string? savedWhenChanged = null;
        _mixer.BeforeChange = () => savedWhenChanged = File.Exists(StateFile) ? File.ReadAllText(StateFile) : null;

        NewDucker().Duck();

        Assert.NotNull(savedWhenChanged);
        Assert.Contains("spotify", savedWhenChanged);
        Assert.Contains("0.8", savedWhenChanged);
    }

    [Fact]
    public void AfterACrash_TheNextStartPutsTheLevelsBack_AndDeletesTheFile()
    {
        _mixer.Add("spotify", processId: 1, volume: 0.8f);
        NewDucker().Duck();

        // The app died while recording: nothing called Restore. The next start makes a new ducker.
        NewDucker().RestoreAfterCrash();

        Assert.Equal(0.8f, _mixer.Volume("spotify"), 3);
        Assert.False(File.Exists(StateFile));
    }

    [Fact]
    public void AfterACleanRun_TheNextStartChangesNothing()
    {
        _mixer.Add("spotify", processId: 1, volume: 0.8f);

        NewDucker().RestoreAfterCrash();

        Assert.Equal(0.8f, _mixer.Volume("spotify"), 3);
        Assert.Equal(0, _mixer.Changes);
    }

    [Fact]
    public void ALevelTheUserChangedMeanwhile_IsLeftAsTheUserSetIt()
    {
        _mixer.Add("spotify", processId: 1, volume: 0.8f);
        _mixer.Add("chrome", processId: 2, volume: 0.5f);
        AudioDucker ducker = NewDucker();
        ducker.Duck();

        _mixer.Set("spotify", 0.6f);
        ducker.Restore();

        Assert.Equal(0.6f, _mixer.Volume("spotify"), 3);
        Assert.Equal(0.5f, _mixer.Volume("chrome"), 3);
    }

    [Fact]
    public void AnAppThatClosedMeanwhile_IsSkipped()
    {
        _mixer.Add("spotify", processId: 1, volume: 0.8f);
        _mixer.Add("chrome", processId: 2, volume: 0.5f);
        AudioDucker ducker = NewDucker();
        ducker.Duck();

        _mixer.Remove("spotify");
        ducker.Restore();

        Assert.Equal(0.5f, _mixer.Volume("chrome"), 3);
        Assert.False(File.Exists(StateFile));
    }

    [Fact]
    public void AnAppThatStartedPlayingMeanwhile_IsNotTouched()
    {
        _mixer.Add("spotify", processId: 1, volume: 0.8f);
        AudioDucker ducker = NewDucker();
        ducker.Duck();

        _mixer.Add("teams", processId: 3, volume: 0.7f);
        ducker.Restore();

        Assert.Equal(0.7f, _mixer.Volume("teams"), 3);
    }

    [Fact]
    public void Off_ChangesNothing()
    {
        _enabled = false;
        _mixer.Add("spotify", processId: 1, volume: 0.8f);
        _media.Playing.Add("Spotify.exe");
        AudioDucker ducker = NewDucker();

        ducker.Duck();

        Assert.Equal(0.8f, _mixer.Volume("spotify"), 3);
        Assert.Equal(["Spotify.exe"], _media.Playing);
        Assert.False(File.Exists(StateFile));
    }

    [Fact]
    public void TurnedOffWhileRecording_StillPutsTheLevelsBack_AndPlaysAgain()
    {
        _mixer.Add("spotify", processId: 1, volume: 0.8f);
        _media.Playing.Add("Spotify.exe");
        AudioDucker ducker = NewDucker();
        ducker.Duck();

        _enabled = false;
        ducker.Restore();

        Assert.Equal(0.8f, _mixer.Volume("spotify"), 3);
        Assert.Equal(["Spotify.exe"], _media.Playing);
    }

    [Fact]
    public void SilentApps_AndNoOtherApps_WriteNoFile()
    {
        _mixer.Add("muted", processId: 1, volume: 0f);
        _mixer.Add("voicectrl", processId: OwnProcess, volume: 1.0f);

        NewDucker().Duck();

        Assert.False(File.Exists(StateFile));
        Assert.Equal(0, _mixer.Changes);
    }

    [Fact]
    public void ASecondDuck_BeforeRestore_KeepsTheFirstLevels_AndPausedMedia()
    {
        _mixer.Add("spotify", processId: 1, volume: 0.8f);
        _media.Playing.Add("Spotify.exe");
        AudioDucker ducker = NewDucker();

        ducker.Duck();
        ducker.Duck();
        ducker.Restore();

        Assert.Equal(0.8f, _mixer.Volume("spotify"), 3);
        Assert.Equal(["Spotify.exe"], _media.Playing);
    }

    [Fact]
    public void AMixerThatFails_NeverStopsADictation()
    {
        _mixer.Add("spotify", processId: 1, volume: 0.8f);
        _mixer.Throws = new InvalidOperationException("audio service restarting");
        AudioDucker ducker = NewDucker();

        ducker.Duck();
        ducker.Restore();
        ducker.RestoreAfterCrash();
    }

    [Fact]
    public void AnUnreadableLeftoverFile_IsDeleted()
    {
        _mixer.Add("spotify", processId: 1, volume: 0.2f);
        File.WriteAllText(StateFile, "{ not json");

        NewDucker().RestoreAfterCrash();

        Assert.False(File.Exists(StateFile));
        Assert.Equal(0.2f, _mixer.Volume("spotify"), 3);
    }

    [Fact]
    public void TheFile_KeepsOnlyLevels()
    {
        _mixer.Add("spotify", processId: 1, volume: 0.8f);

        NewDucker().Duck();

        using JsonDocument saved = JsonDocument.Parse(File.ReadAllText(StateFile));
        JsonElement session = saved.RootElement.GetProperty("sessions")[0];
        Assert.Equal("spotify", session.GetProperty("id").GetString());
        Assert.Equal(0.8f, session.GetProperty("volume").GetSingle(), 3);
        Assert.Equal(0.2f, session.GetProperty("ducked").GetSingle(), 3);
    }

    private sealed class FakeMedia(List<string> calls) : IMediaSessions
    {
        public List<string> Playing { get; } = [];

        public List<string> Paused { get; } = [];

        public Exception? Throws { get; set; }

        public IReadOnlyList<string> PausePlaying()
        {
            calls.Add("pause");
            if (Throws is not null)
            {
                throw Throws;
            }

            List<string> paused = [.. Playing];
            Playing.Clear();
            Paused.AddRange(paused);
            return paused;
        }

        public void Play(IReadOnlyList<string> sessions)
        {
            calls.Add("play");
            if (Throws is not null)
            {
                throw Throws;
            }

            foreach (string session in sessions)
            {
                if (Paused.Remove(session))
                {
                    Playing.Add(session);
                }
            }
        }
    }

    private sealed class FakeMixer(List<string> calls) : IAudioSessionMixer
    {
        private readonly Dictionary<string, (int ProcessId, float Volume)> _sessions = [];

        public Action? BeforeChange { get; set; }

        public Exception? Throws { get; set; }

        public int Changes { get; private set; }

        public void Add(string id, int processId, float volume) => _sessions[id] = (processId, volume);

        public void Remove(string id) => _sessions.Remove(id);

        public void Set(string id, float volume) => _sessions[id] = (_sessions[id].ProcessId, volume);

        public float Volume(string id) => _sessions[id].Volume;

        public IReadOnlyList<AudioSessionLevel> Sessions()
        {
            if (Throws is not null)
            {
                throw Throws;
            }

            return _sessions.Select(s => new AudioSessionLevel(s.Key, s.Value.ProcessId, s.Value.Volume)).ToList();
        }

        public void SetVolumes(IReadOnlyDictionary<string, float> volumes)
        {
            if (Throws is not null)
            {
                throw Throws;
            }

            calls.Add("set");
            BeforeChange?.Invoke();
            foreach ((string id, float volume) in volumes)
            {
                if (_sessions.ContainsKey(id))
                {
                    Set(id, volume);
                    Changes++;
                }
            }
        }
    }
}
