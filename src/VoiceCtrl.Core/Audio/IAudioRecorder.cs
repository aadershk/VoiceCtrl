namespace VoiceCtrl.Core.Audio;

/// <summary>
/// The microphone as the Dictation engine sees it. An interface so every Dictation rule can be
/// unit tested against a fake, with no real audio device.
/// </summary>
public interface IAudioRecorder
{
    /// <summary>Microphone level, 0..1, while recording. Raised on the capture thread.</summary>
    event Action<float>? LevelChanged;

    /// <summary>The recording as 16 kHz mono samples, in order, while a handler is attached, so
    /// Offline can transcribe while the person talks (4.1 · 16). Raised on the capture thread.
    /// Attach before <see cref="Start"/>, or the start of the recording is missed.</summary>
    event Action<float[]>? Samples;

    /// <summary>Opens the capture device and starts recording. Throws if no microphone can be opened.</summary>
    void Start();

    /// <summary>Stops recording and returns the whole clip.</summary>
    Task<AudioClip> StopAsync();
}
