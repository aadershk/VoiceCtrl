using System.Diagnostics;
using SherpaOnnx;
using VoiceCtrl.Core.Audio;
using VoiceCtrl.Core.Logging;

namespace VoiceCtrl.Core.Transcription;

/// <summary>
/// Decoding in pieces (4.1 · 16). A recording is cut at pauses (<see cref="PauseCutter"/>) and each
/// piece is decoded on its own: while the person is still talking for a live Dictation, after the
/// fact for a whole clip, with the same cuts either way. Kept apart so the client stays under the
/// 500-line limit.
/// </summary>
public sealed partial class LocalTranscriptionClient
{
    /// <summary>The live copy may differ from the finished clip by a few milliseconds (each is
    /// resampled on its own); more than this means samples were lost, and the clip is decoded whole.</summary>
    private const int LiveMismatchSamples = 16000 / 4;

    /// <summary>Starts decoding a Dictation while it is spoken. Quick: nothing is decoded until the
    /// first piece is cut, about ten seconds in.</summary>
    public ILiveTranscript BeginLive() => new LiveTranscript(this);

    /// <summary>The speech model's raw text for a whole clip, cut into the same pieces a live
    /// recording of it would have been (4.1 · 16), so a Retry hears it as the Dictation did. A piece
    /// of silence is skipped, unless it is the whole clip.</summary>
    private async Task<string> RecognizeAsync(byte[] wavBytes, CancellationToken cancellationToken)
    {
        using IDisposable? speechFirst = _smartCleanup?.SpeechFirst(_numThreads);
        IReadOnlyList<CutPiece> pieces = PauseCutter.Split(ReadMonoFloatSamples(wavBytes), CutRules.Current);
        var texts = new List<string>();
        foreach (CutPiece piece in pieces.Where(piece => piece.HasSpeech || pieces.Count == 1))
        {
            texts.Add(await DecodePieceAsync(piece.Samples, cancellationToken).ConfigureAwait(false));
        }

        return JoinPieces(texts);
    }

    private string JoinPieces(IReadOnlyList<string> texts) => PieceJoiner.Join(texts, _builtIn().IsOrdinaryWord);

    /// <summary>The speech model's raw text for one piece of a recording (or a whole short one).
    /// Resets the idle unload timer.</summary>
    private async Task<string> DecodePieceAsync(float[] piece, CancellationToken cancellationToken)
    {
        float[] samples = SpeechConditioner.Condition(piece, _conditioning);
        string rawText;

        await _recognizerLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            OfflineRecognizer recognizer = await EnsureRecognizerLoadedNoLockAsync(cancellationToken).ConfigureAwait(false);

            // Whisper hears only the first 30 s of what it is given; Parakeet takes the whole clip.
            rawText = _loadedModel!.Kind == OfflineModelKind.Whisper
                ? string.Join(' ', SpeechSplitter.Split(samples)
                    .Select(piece => Decode(recognizer, piece).Trim())
                    .Where(text => text.Length > 0))
                : Decode(recognizer, samples);

            // Beam search can answer nothing or "Yeah." for real speech (upstream bug); greedy does not.
            if (_loadedHotwords is not null && HotwordBias.LooksLikeBeamFailure(rawText) && samples.Length >= MinSamplesForFallback)
            {
                SimpleFileLogger.LogInfo("Hotword decode came back empty; decoding again without it.");
                rawText = DecodeGreedyNoLock(samples);
            }
        }
        finally
        {
            _recognizerLock.Release();
        }

        ResetIdleTimer();
        return rawText;
    }

    /// <summary>1.5 s of audio at 16 kHz: shorter than this after the silence trim, an empty answer is the truth.</summary>
    private const int MinSamplesForFallback = 24000;

    /// <summary>Caller must hold <see cref="_recognizerLock"/>. The second recognizer is a whole
    /// second copy of the model (~0.7 GB), so it is built only when the rare bug hits and let go
    /// at once (4.1 · 85; never seen in 143 of the owner's Dictations).</summary>
    private string DecodeGreedyNoLock(float[] samples)
    {
        using OfflineRecognizer greedy = _recognizerFactory(
            BuildRecognizerConfig(_loadedModel!, _loadedModelDirectory!, _numThreads, provider: _loadedProvider));
        return Decode(greedy, samples);
    }

    private static string Decode(OfflineRecognizer recognizer, float[] samples)
    {
        using OfflineStream stream = recognizer.CreateStream();
        stream.AcceptWaveform(16000, samples);
        recognizer.Decode(stream);
        return stream.Result.Text;
    }

    /// <summary>
    /// One Dictation decoded while it is spoken: every piece but the last is text by the time the
    /// person lets go. Where Smart cleanup runs, a long Dictation's text is also cleaned a part at a
    /// time as the pieces come in (<see cref="LiveCleanup"/>), so the release leaves only the end to clean.
    /// </summary>
    private sealed class LiveTranscript : ILiveTranscript
    {
        private readonly LocalTranscriptionClient _owner;
        private readonly LivePieces _pieces;
        private readonly object _lock = new();
        private readonly List<string> _heard = [];
        private readonly Lazy<PromptContext> _context;
        private LiveCleanup? _cleanup;
        private bool _cleanupDecided;
        private bool _disposed;
        private bool _released;
        private EngineTrace? _trace;
        private bool _traceBegun;

        public LiveTranscript(LocalTranscriptionClient owner)
        {
            _owner = owner;

            // The start window is pinned for the whole Dictation, so the app read later is this one's.
            _context = new Lazy<PromptContext>(owner.SmartCleanupContext);
            _pieces = new LivePieces(owner.DecodePieceAsync, CutRules.Current, OnPieceHeard);
        }

        public void Feed(float[] samples) => _pieces.Feed(samples);

        /// <summary>On the decoding worker, after each piece. Whether Smart cleanup will run is
        /// decided here, at the first piece, rather than at the key press, which must be quick.</summary>
        private void OnPieceHeard(int index, string text)
        {
            LiveCleanup? cleanup;
            string soFar;
            bool released;
            lock (_lock)
            {
                released = _released;
                _heard.Add(text);
                if (!_cleanupDecided && !_disposed)
                {
                    _cleanupDecided = true;
                    _cleanup = _owner._smartCleanup is { IsAvailable: true } ? new LiveCleanup(RefinePartAsync, CanCleanInTime, CleanupParts.MinWordsFor(_context.Value)) : null;
                }

                cleanup = _cleanup;
                soFar = _owner.JoinPieces(_heard);
            }

            cleanup?.Heard(soFar, released);
        }

        /// <summary>No time given: the person is still talking, so nobody waits on this part yet.</summary>
        private Task<RefinedPart> RefinePartAsync(string rawText, bool smart, TimeSpan? within, CancellationToken cancellationToken) =>
            _owner.RefinePartAsync(
                rawText, within is null ? _context.Value with { WhileTalking = true } : _context.Value, smart, Trace(), cancellationToken, within);

        private CleanupInTime CanCleanInTime(CleanupLeft left) => _owner._smartCleanup?.CanCleanInTime(left, _context.Value) ?? CleanupInTime.All;

        /// <summary>The engine record's trace for this Dictation; its parts are cleaned one at a time,
        /// so it is never touched by two at once.</summary>
        private EngineTrace? Trace()
        {
            if (!_traceBegun)
            {
                _trace = _owner._engine?.Begin();
                _traceBegun = true;
            }

            return _trace;
        }

        public async Task<string?> TranscribeAsync(byte[] wavBytes, CancellationToken cancellationToken)
        {
            Stopwatch clock = Stopwatch.StartNew();
            lock (_lock)
            {
                _released = true;
            }

            IReadOnlyList<string>? texts;
            using (_owner._smartCleanup?.SpeechFirst(_owner._numThreads))
            {
                texts = await _pieces.FinishAsync(cancellationToken).ConfigureAwait(false);
            }

            long clipSamples = SampleCount(wavBytes);
            LiveCleanup? cleanup;
            lock (_lock)
            {
                cleanup = _cleanup;
            }

            string rawText;
            if (texts is null || Math.Abs(_pieces.Heard - clipSamples) > LiveMismatchSamples)
            {
                SimpleFileLogger.LogInfo(texts is null
                    ? "Offline: a piece could not be decoded while talking; decoding the whole recording."
                    : $"Offline: the live copy has {_pieces.Heard} samples, the recording {clipSamples}; decoding the whole recording.");
                cleanup?.Dispose();
                cleanup = null;
                rawText = await _owner.RecognizeAsync(wavBytes, cancellationToken).ConfigureAwait(false);
            }
            else
            {
                rawText = _owner.JoinPieces(texts);
                SimpleFileLogger.LogInfo(
                    $"Offline: transcribed while talking in {texts.Count} piece(s); speech text ready {clock.ElapsedMilliseconds} ms after the release.");
            }

            if (string.IsNullOrWhiteSpace(rawText))
            {
                return null;
            }

            if (cleanup is not { HasParts: true })
            {
                cleanup?.Dispose();
                return await _owner.TranscribeRecordedAsync(rawText, cancellationToken, clock).ConfigureAwait(false);
            }

            IReadOnlyList<RefinedPart> parts = await cleanup.FinishAsync(
                rawText, CleanupTiming.ReleaseBudgetFor(_context.Value.CleanupLevel) - clock.Elapsed, CleanupTiming.MaxLimit - clock.Elapsed, cancellationToken).ConfigureAwait(false);
            string text = _owner.FinishParts(parts, _context.Value);
            SimpleFileLogger.LogInfo($"Offline: cleaned in {parts.Count} parts while talking; text ready {clock.ElapsedMilliseconds} ms after the release.");
            if (Trace() is { } trace)
            {
                _owner._engine!.Complete(trace, clock.ElapsedMilliseconds);
            }

            return text;
        }

        /// <summary>16-bit mono samples in a recorder clip (a 44-byte header, then the samples).</summary>
        private static long SampleCount(byte[] wavBytes) => Math.Max(0, wavBytes.Length - 44) / 2;

        public void Dispose()
        {
            lock (_lock)
            {
                _disposed = true;
                _cleanup?.Dispose();
            }

            _pieces.Dispose();
        }
    }

    /// <summary>A long Dictation's cleaned parts as its Transcription: joined, the Original kept when
    /// anything changed, and the paste layout run once over the whole text.</summary>
    private string FinishParts(IReadOnlyList<RefinedPart> parts, PromptContext context)
    {
        if (parts.Any(part => part.Changed))
        {
            _ledger?.Record(string.Join(" ", parts.Select(part => part.Heard.Trim()).Where(heard => heard.Length > 0)));
        }

        return PasteLayout.Finish(LiveCleanup.Join(parts.Select(part => part.Text)), context, _builtIn().IsOrdinaryWord);
    }
}
