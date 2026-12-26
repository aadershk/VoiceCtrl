namespace VoiceCtrl.Core.Transcription;

/// <summary>A transcription client that can hear a Dictation while it is still being spoken (4.1 · 16).</summary>
public interface ILiveTranscription
{
    /// <summary>Starts transcribing a Dictation as it is spoken, or null when this Dictation will not
    /// be transcribed on this PC (Online). Called just before the recording starts, so it must be quick.</summary>
    ILiveTranscript? BeginLive();
}

/// <summary>
/// One Dictation being transcribed while it is spoken. The recorder's samples go to <see cref="Feed"/>
/// as they arrive; after the release, <see cref="TranscribeAsync"/> finishes from the work already
/// done, and transcribes the whole clip instead when the live copy can't be trusted. Disposing it
/// drops whatever is still in progress.
/// </summary>
public interface ILiveTranscript : IDisposable
{
    /// <summary>The next 16 kHz mono samples of the recording. Called on the capture thread; does
    /// nothing once the transcript is finished or disposed.</summary>
    void Feed(float[] samples);

    /// <summary>The Dictation's text, as <see cref="ITranscriptionClient.TranscribeAsync"/> would give
    /// it for <paramref name="wavBytes"/>, the finished clip.</summary>
    Task<string?> TranscribeAsync(byte[] wavBytes, CancellationToken cancellationToken);
}
