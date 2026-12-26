using VoiceCtrl.Core.Audio;
using VoiceCtrl.Core.Logging;
using VoiceCtrl.Core.Transcription;

namespace VoiceCtrl.Core.Dictation;

/// <summary>
/// Transcribing while the person talks (4.1 · 16): an Offline Dictation's samples go to its live
/// transcript as they are recorded, so only the last piece is left after the release. Kept apart
/// so the controller stays under the 500-line limit.
/// </summary>
public sealed partial class DictationController
{
    /// <summary>Where the recorder's live samples go while a Dictation records; null otherwise.</summary>
    private Action<float[]>? _liveFeed;

    /// <summary>
    /// Starts transcribing the Dictation about to record while it is spoken, when its engine can
    /// (Offline). Attached before the recorder starts, so it hears the whole recording. A rewrite's
    /// instruction is short and is not a Dictation, so it never goes live.
    /// </summary>
    private ILiveTranscript? BeginLive(bool isRewrite)
    {
        if (isRewrite || _collaborators.Transcription is not ILiveTranscription engine)
        {
            return null;
        }

        ILiveTranscript? live;
        try
        {
            live = engine.BeginLive();
        }
        catch (Exception ex)
        {
            // The Dictation is still transcribed, whole, after the release.
            SimpleFileLogger.LogError("BeginLive", ex);
            return null;
        }

        if (live is not null)
        {
            _liveFeed = live.Feed;
            _collaborators.Recorder.Samples += _liveFeed;
        }

        return live;
    }

    /// <summary>Stops the recorder; its live samples then go nowhere until the next Dictation.</summary>
    private async Task<AudioClip> StopRecorderAsync()
    {
        try
        {
            return await _collaborators.Recorder.StopAsync().ConfigureAwait(true);
        }
        finally
        {
            DetachLive();
        }
    }

    private void DetachLive()
    {
        if (_liveFeed is { } feed)
        {
            _collaborators.Recorder.Samples -= feed;
            _liveFeed = null;
        }
    }

    /// <summary>The Dictation's text: from its live transcript when it has one, else the whole clip.</summary>
    private static Task<string?> TranscribeAsync(ActiveDictation dictation, byte[] audio, ITranscriptionClient client) =>
        dictation.Live is { } live
            ? live.TranscribeAsync(audio, dictation.Cancellation.Token)
            : client.TranscribeAsync(audio, dictation.Cancellation.Token);
}
