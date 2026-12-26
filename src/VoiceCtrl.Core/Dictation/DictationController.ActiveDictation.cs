namespace VoiceCtrl.Core.Dictation;

public sealed partial class DictationController
{
    private sealed class ActiveDictation(DateTimeOffset startedAt, bool startedByHold, string? appName)
    {
        public DateTimeOffset StartedAt { get; } = startedAt;

        public bool StartedByHold { get; } = startedByHold;

        /// <summary>The app the Dictation is for, read when it starts (the Overlay never takes focus).</summary>
        public string? AppName { get; } = appName;

        public bool IsListening { get; set; } = true;

        /// <summary>Hands-free: the recording stays on after the keys are released, until the
        /// next press (VED-74).</summary>
        public bool IsLocked { get; init; }

        /// <summary>The box the Dictation began in, with Paste where I started on; null pastes
        /// wherever the cursor is when the text is ready.</summary>
        public Injection.PasteTarget? Target { get; init; }

        /// <summary>True for a rewrite by voice: the clip is an instruction for some text, not a Dictation.</summary>
        public bool IsRewrite { get; init; }

        /// <summary>Set for a Saved rewrite run by its key (4.1 · 19): a rewrite with its instruction
        /// already written, so nothing is recorded.</summary>
        public Rewrite.SavedRewrite? SavedRewrite { get; init; }

        /// <summary>Its transcription while it is spoken (Offline, 4.1 · 16); null when it is
        /// transcribed whole after the release.</summary>
        public Transcription.ILiveTranscript? Live { get; init; }

        /// <summary>Its Names from screen read (4.1 · 21), finished or not.</summary>
        public Task ScreenNames { get; init; } = Task.CompletedTask;

        /// <summary>True once a rewrite turned out to be an Email request and its email is being
        /// written (ticket 57).</summary>
        public bool IsWriting { get; set; }

        /// <summary>Set when this is an Overlay Retry of a kept Failed Dictation.</summary>
        public FailedDictation? RetryOf { get; init; }

        public CancellationTokenSource Cancellation { get; } = new();

        /// <summary>A rewrite's text, looked for as the rewrite starts (4.1 · 84): the user's
        /// selection, or else the last Dictation, selected in the app while the user speaks.</summary>
        public Task<RewriteSource>? Source { get; set; }

        /// <summary>True once the rewrite replaced its text or gave it back, so it is let go only once.</summary>
        public bool SourceSettled { get; set; }

        /// <summary>The recorded clip once recording has stopped, so a Cancel while Transcribing
        /// can keep it (ADR-0004).</summary>
        public byte[]? Audio { get; set; }

        public TimeSpan AudioLength { get; set; }

        /// <summary>True when the recording ended because it reached the cap.</summary>
        public bool HitLimit { get; set; }

        /// <summary>The "a minute left" and "limit reached" clocks, dropped when recording ends.</summary>
        public IDisposable[]? LimitTimers { get; set; }

        public void DisposeLimitTimers()
        {
            foreach (IDisposable timer in LimitTimers ?? [])
            {
                timer.Dispose();
            }

            LimitTimers = null;
        }
    }
}
