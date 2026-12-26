using System.Net.Http;
using VoiceCtrl.Core.Audio;
using VoiceCtrl.Core.Dictation;
using VoiceCtrl.Core.EmailRequests;
using VoiceCtrl.Core.Injection;
using VoiceCtrl.Core.Rewrite;
using VoiceCtrl.Core.Transcription;

namespace VoiceCtrl.Core.Tests.Dictation;

internal sealed class FakeRecorder : IAudioRecorder
{
    public event Action<float>? LevelChanged;

    public event Action<float[]>? Samples;

    /// <summary>True while something listens to the live samples.</summary>
    public bool HasSampleListener => Samples is not null;

    /// <summary>Delivers live samples, as the capture thread does while recording.</summary>
    public void Speak(float[] samples) => Samples?.Invoke(samples);

    public bool IsRecording { get; private set; }

    public int Starts { get; private set; }

    public Exception? StartThrows { get; set; }

    /// <summary>Length of the clip StopAsync returns; one second is comfortably "not silent".</summary>
    public TimeSpan ClipLength { get; set; } = TimeSpan.FromSeconds(1);

    /// <summary>The WAV bytes StopAsync returns; null makes a one-byte stand-in.</summary>
    public byte[]? ClipBytes { get; set; }

    public void Start()
    {
        if (StartThrows is not null)
        {
            throw StartThrows;
        }

        // Like the real recorder: a start while it still reports recording does nothing.
        if (IsRecording)
        {
            return;
        }

        Starts++;
        IsRecording = true;
        Started?.Invoke();
    }

    /// <summary>Called as the microphone opens, e.g. to let time pass while it is slow to.</summary>
    public Action? Started { get; set; }

    public Exception? StopThrows { get; set; }

    /// <summary>When set, StopAsync keeps reporting "recording" until the test completes it, like
    /// the real recorder between StopRecording and its last flushed buffer.</summary>
    public TaskCompletionSource? StopGate { get; set; }

    public async Task<AudioClip> StopAsync()
    {
        if (StopGate is not null)
        {
            await StopGate.Task;
        }

        IsRecording = false;
        if (StopThrows is not null)
        {
            throw StopThrows;
        }

        return new AudioClip(ClipBytes ?? [(byte)Starts], ClipLength);
    }

    public void RaiseLevel(float level) => LevelChanged?.Invoke(level);
}

/// <summary>Answers each transcription from a queue of scripted outcomes, or holds it open until
/// the test calls <see cref="Complete"/> when <see cref="Hold"/> is set.</summary>
internal sealed class FakeTranscriber : ITranscriptionClient, ILiveTranscription
{
    private readonly Queue<Func<string?>> _scripted = new();
    private TaskCompletionSource<string?>? _held;

    public bool Hold { get; set; }

    /// <summary>When set, each Dictation is transcribed while it is spoken, as Offline does;
    /// otherwise BeginLive answers null, as Online does.</summary>
    public bool OffersLive { get; set; }

    public List<FakeLiveTranscript> LiveTranscripts { get; } = [];

    public ILiveTranscript? BeginLive()
    {
        if (!OffersLive)
        {
            return null;
        }

        var live = new FakeLiveTranscript(this);
        LiveTranscripts.Add(live);
        return live;
    }

    public List<byte[]> Calls { get; } = [];

    public CancellationToken LastToken { get; private set; }

    public void Returns(string? text) => _scripted.Enqueue(() => text);

    /// <summary>The text is worked out when the transcription is asked for, not before.</summary>
    public void ReturnsFrom(Func<string?> text) => _scripted.Enqueue(text);

    public void Throws(Exception ex) => _scripted.Enqueue(() => throw ex);

    public void Complete(string? text) => _held!.SetResult(text);

    /// <summary>Called at each prime, when a Dictation starts.</summary>
    public Action? Primed { get; set; }

    public Task PrewarmConnectionAsync(CancellationToken cancellationToken = default)
    {
        Primed?.Invoke();
        return Task.CompletedTask;
    }

    public Task<string?> TranscribeAsync(byte[] wavBytes, CancellationToken cancellationToken = default)
    {
        Calls.Add(wavBytes);
        LastToken = cancellationToken;
        if (Hold)
        {
            _held = new TaskCompletionSource<string?>();
            cancellationToken.Register(() => _held.TrySetCanceled(cancellationToken));
            return _held.Task;
        }

        try
        {
            return Task.FromResult(_scripted.Count > 0 ? _scripted.Dequeue()() : "hello world");
        }
        catch (Exception ex)
        {
            return Task.FromException<string?>(ex);
        }
    }

    public void Dispose()
    {
    }
}

/// <summary>Notes the samples it hears; its text comes from the transcriber's script.</summary>
internal sealed class FakeLiveTranscript(FakeTranscriber owner) : ILiveTranscript
{
    public List<float> Heard { get; } = [];

    public bool Finished { get; private set; }

    public bool Disposed { get; private set; }

    public void Feed(float[] samples)
    {
        if (!Disposed)
        {
            Heard.AddRange(samples);
        }
    }

    public Task<string?> TranscribeAsync(byte[] wavBytes, CancellationToken cancellationToken)
    {
        Finished = true;
        return owner.TranscribeAsync(wavBytes, cancellationToken);
    }

    public void Dispose() => Disposed = true;
}

/// <summary>An email writer that applies when <see cref="InAnEmailApp"/> is set, takes
/// <see cref="RequestWords"/> for an Email request and writes <see cref="Email"/>; with
/// <see cref="Hold"/>, the write waits for <see cref="Complete"/>.</summary>
internal sealed class FakeEmailWriter : IEmailWriter
{
    private TaskCompletionSource<string?>? _held;

    public bool InAnEmailApp { get; set; }

    public string? RequestWords { get; set; }

    public string? Email { get; set; } = "Dear Mark,\n\nThank you for your time.\n\nKind regards,\nAlex";

    public Exception? Throws { get; set; }

    public bool Hold { get; set; }

    public List<EmailRequest> Writes { get; } = [];

    public int Prewarms { get; private set; }

    public bool AppliesHere() => InAnEmailApp;

    public EmailRequest? ForInstruction(string instruction) =>
        InAnEmailApp && instruction == RequestWords ? new EmailRequest(instruction, "Mark") : null;

    public Task<string?> WriteAsync(EmailRequest request, CancellationToken cancellationToken)
    {
        Writes.Add(request);
        if (Throws is not null)
        {
            return Task.FromException<string?>(Throws);
        }

        if (!Hold)
        {
            return Task.FromResult(Email);
        }

        _held = new TaskCompletionSource<string?>();
        cancellationToken.Register(() => _held.TrySetCanceled(cancellationToken));
        return _held.Task;
    }

    public void Complete(string? email) => _held!.SetResult(email);

    public Task PrewarmAsync(CancellationToken cancellationToken = default)
    {
        Prewarms++;
        return Task.CompletedTask;
    }
}

/// <summary>A focused app with <see cref="Selected"/> selected, or nothing when it is null.</summary>
internal sealed class FakeSelection : ISelectionAccess
{
    public string? Selected { get; set; }

    /// <summary>Where the last Dictation is found at the press.</summary>
    public PrecedingText Preceding { get; set; } = PrecedingText.Selected;

    /// <summary>Whether it is still selected (or, in a command line, erased) right before the paste.</summary>
    public bool StillThere { get; set; } = true;

    /// <summary>What was asked, in order: "copy", "select:&lt;text&gt;", "still", "erase", "unselect".</summary>
    public List<string> Asked { get; } = [];

    /// <summary>What each copy finds, in order, before falling back to <see cref="Selected"/>:
    /// lets a test change the selection between two copies (the user moved to another chat).</summary>
    public Queue<string?> Copies { get; } = new();

    public Task<string?> CopySelectionAsync(CancellationToken cancellationToken)
    {
        Asked.Add("copy");
        return Task.FromResult(Copies.Count > 0 ? Copies.Dequeue() : Selected);
    }

    public Task<bool> WaitForKeysUpAsync(CancellationToken cancellationToken) => Task.FromResult(true);

    public Task<PrecedingText> SelectPrecedingAsync(string text, CancellationToken cancellationToken)
    {
        Asked.Add($"select:{text}");
        return Task.FromResult(Preceding);
    }

    public Task<bool> IsStillSelectedAsync(CancellationToken cancellationToken)
    {
        Asked.Add("still");
        return Task.FromResult(StillThere);
    }

    public Task<bool> EraseInTerminalAsync(CancellationToken cancellationToken)
    {
        Asked.Add("erase");
        return Task.FromResult(StillThere);
    }

    public Task UnselectAsync()
    {
        Asked.Add("unselect");
        return Task.CompletedTask;
    }
}

internal sealed class FakeInjector : ITextInjector
{
    public List<string> Pasted { get; } = [];

    public InjectionResult Result { get; set; } = InjectionResult.Injected;

    /// <summary>Everything sent, in order: each paste's text, and "⏎" for each Enter.</summary>
    public List<string> Sent { get; } = [];

    public int Enters { get; private set; }

    public void PressEnter()
    {
        Enters++;
        Sent.Add("⏎");
    }

    public Task<InjectionResult> InjectAsync(string text)
    {
        Pasted.Add(text);
        Sent.Add(text);
        return Task.FromResult(Result);
    }
}

/// <summary>Paste where I started's start boxes: each capture is a numbered target, and the test
/// says where the cursor is for each one.</summary>
internal sealed class FakePasteTargets : IPasteTargets
{
    public List<PasteTarget> Captured { get; } = [];

    public List<bool> RecordBoxAsked { get; } = [];

    /// <summary>Where the cursor is, per capture number (0 = the first Dictation's box).</summary>
    public Dictionary<int, PasteTargetCheck> Where { get; } = [];

    /// <summary>Whether the start box takes text in the background (an old-style plain text box).</summary>
    public bool TakesTextInBackground { get; set; }

    public List<string> InsertedInBackground { get; } = [];

    public string AppName { get; set; } = "Slack";

    public PasteTarget Capture(bool recordBox)
    {
        RecordBoxAsked.Add(recordBox);
        var target = new PasteTarget { AppName = AppName, Record = Captured.Count };
        Captured.Add(target);
        return target;
    }

    /// <summary>The checks asked for an exact box (a rewrite), in order.</summary>
    public List<bool> ExactBoxAsked { get; } = [];

    public Task<PasteTargetCheck> CheckAsync(PasteTarget target, bool exactBox = false)
    {
        ExactBoxAsked.Add(exactBox);
        return Task.FromResult(Where.GetValueOrDefault((int)target.Record!, PasteTargetCheck.InTheBox));
    }

    public Task<bool> TryInsertInBackgroundAsync(PasteTarget target, string text)
    {
        if (TakesTextInBackground)
        {
            InsertedInBackground.Add(text);
        }

        return Task.FromResult(TakesTextInBackground);
    }
}

internal sealed class FakeSoundCues : ISoundCues
{
    public List<SoundCue> Played { get; } = [];

    public void Play(SoundCue cue) => Played.Add(cue);
}

internal sealed class FakeDucker : IAudioDucker
{
    public bool IsDucked { get; private set; }

    public void Duck() => IsDucked = true;

    public void Restore() => IsDucked = false;
}

internal sealed class FakeForegroundApp : IForegroundApp
{
    public string? Name { get; set; } = "Notepad";

    public string? CurrentAppName() => Name;
}

/// <summary>Records what Learned words was told, in order: "watch:&lt;text&gt;" and "stop".</summary>
internal sealed class FakePasteEdits : IPasteEdits
{
    public List<string> Calls { get; } = [];

    public void Watch(string pasted) => Calls.Add($"watch:{pasted}");

    public void Stop() => Calls.Add("stop");
}

/// <summary>Names from screen: counts the reads; each finishes when <see cref="Finish"/> says,
/// or at once when <see cref="Slow"/> is off.</summary>
internal sealed class FakeScreenNames : IScreenNames
{
    private TaskCompletionSource? _read;

    public int Reads { get; private set; }

    public bool Slow { get; set; }

    public bool Finished => _read?.Task.IsCompleted ?? false;

    public Task ReadAsync()
    {
        Reads++;
        _read = new TaskCompletionSource();
        if (!Slow)
        {
            _read.SetResult();
        }

        return _read.Task;
    }

    public void Finish() => _read!.TrySetResult();
}

/// <summary>A manual clock: time moves only when the test calls <see cref="Advance"/>, and due
/// callbacks run synchronously inside it.</summary>
internal sealed class FakeTimer : IDictationTimer
{
    private readonly List<(DateTimeOffset Due, Action Callback, Handle Handle)> _pending = [];

    public DateTimeOffset UtcNow { get; private set; } = new(2026, 9, 28, 12, 0, 0, TimeSpan.Zero);

    public IDisposable Schedule(TimeSpan delay, Action callback)
    {
        var handle = new Handle();
        _pending.Add((UtcNow + delay, callback, handle));
        return handle;
    }

    public void Advance(TimeSpan by)
    {
        UtcNow += by;
        foreach (var entry in _pending.Where(p => p.Due <= UtcNow).ToList())
        {
            _pending.Remove(entry);
            if (!entry.Handle.Disposed)
            {
                entry.Callback();
            }
        }
    }

    public void AdvanceMs(double milliseconds) => Advance(TimeSpan.FromMilliseconds(milliseconds));

    private sealed class Handle : IDisposable
    {
        public bool Disposed { get; private set; }

        public void Dispose() => Disposed = true;
    }
}

/// <summary>A 16 kHz mono 16-bit WAV (44-byte header) of digital silence.</summary>
internal static class WavBytes
{
    public static byte[] Silent(TimeSpan length) => new byte[44 + 2 * (int)(16000 * length.TotalSeconds)];
}

/// <summary>One controller wired to a full set of fakes, plus the failures each reason maps from.</summary>
internal sealed class Rig
{
    public FakeRecorder Recorder { get; } = new();
    public FakeTranscriber Transcriber { get; } = new();
    public FakeTranscriber OfflineTranscriber { get; } = new();
    public FakeInjector Injector { get; } = new();
    public FakeRewriter Rewriter { get; } = new();
    public FakeEmailWriter EmailWriter { get; } = new();
    public FakeSelection Selection { get; } = new();
    public FakeSoundCues Cues { get; } = new();
    public FakeDucker Ducker { get; } = new();
    public FakeForegroundApp ForegroundApp { get; } = new();
    public FakeTimer Timer { get; } = new();
    public FakePasteTargets PasteTargets { get; } = new();
    public FakePasteEdits PasteEdits { get; } = new();
    public FakeScreenNames ScreenNames { get; } = new();
    public bool PasteWhereIStarted { get; set; }
    public LastTranscriptionStore Last { get; } = new();
    public DictationHistoryStore History { get; } = DictationHistoryStore.ForTesting();
    public bool ApiKeyMissing { get; set; }
    public bool OfflineModelInstalled { get; set; } = true;
    public bool PressEnter { get; set; }

    /// <summary>Whether a cancelled recording may be kept (Keep Dictations is not "none").</summary>
    public bool KeepCancelled { get; set; } = true;

    /// <summary>The Paste Again key as the settings spell it; null for none.</summary>
    public string? PasteAgainKey { get; set; } = "Ctrl+Shift+V";

    /// <summary>What Smart cleanup would report having replaced; taken by the next Dictation.</summary>
    public string? Original { get; set; }

    /// <summary>The memory line Smart cleanup has due for the next paste (4.1 · 66).</summary>
    public OverlayNotice? MemoryNotice { get; set; }

    public List<OverlayView> Views { get; } = [];
    public List<float> Levels { get; } = [];
    public DictationController Controller { get; }

    public Rig(bool offlineInstalled = true, bool rewriteAvailable = true)
    {
        Controller = new DictationController(new DictationCollaborators
        {
            Recorder = Recorder,
            Transcription = Transcriber,
            OfflineTranscription = offlineInstalled ? OfflineTranscriber : null,
            Injector = Injector,
            Rewriter = rewriteAvailable ? Rewriter : null,
            EmailWriter = EmailWriter,
            Selection = rewriteAvailable ? Selection : null,
            ForegroundApp = ForegroundApp,
            PasteTargets = PasteTargets,
            PasteEdits = PasteEdits,
            ScreenNames = ScreenNames,
            PasteWhereIStarted = () => PasteWhereIStarted,
            SoundCues = Cues,
            Ducker = Ducker,
            Timer = Timer,
            LastTranscription = Last,
            History = History,
            IsApiKeyMissing = () => ApiKeyMissing,
            IsOfflineModelInstalled = () => OfflineModelInstalled,
            PressEnter = () => PressEnter,
            KeepCancelledRecordings = () => KeepCancelled,
            PasteAgainKeyLabel = () => PasteAgainKey,
            TakeOriginal = () =>
            {
                string? original = Original;
                Original = null;
                return original;
            },
            TakeMemoryNotice = () =>
            {
                OverlayNotice? notice = MemoryNotice;
                MemoryNotice = null;
                return notice;
            },
        });
        Controller.ViewChanged += Views.Add;
        Controller.LevelChanged += Levels.Add;
    }

    public OverlayPhase Phase => Controller.View.Phase;

    public static Exception NoInternet() => new HttpRequestException("offline");

    public static Exception TimedOut() => new TaskCanceledException("timeout");

    public static Exception ServiceError() => new TranscriptionException("500");

    /// <summary>Drives one Dictation that fails with <paramref name="failure"/>, started from the
    /// Ready tile, and returns the kept Failed Dictation's id.</summary>
    public async Task<Guid> FailOneAsync(Exception? failure = null)
    {
        if (Phase == OverlayPhase.Hidden)
        {
            await Controller.ToggleBar();
        }

        Transcriber.Throws(failure ?? NoInternet());
        await Controller.Tap();
        await Controller.Tap();
        return Controller.FailedDictations[0].Id;
    }
}
