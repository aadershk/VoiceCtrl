using System.Threading.Channels;
using VoiceCtrl.Core.Audio;
using VoiceCtrl.Core.Logging;

namespace VoiceCtrl.Core.Transcription;

/// <summary>
/// Transcribes one recording in pieces while it is still going on (4.1 · 16). Samples go in as the
/// recorder delivers them, <see cref="PauseCutter"/> marks where pieces end, and each finished piece
/// is decoded on one background worker while the person keeps talking, so after the release only the
/// last piece is left. A piece with no speech in it (the pause after the last word) is not decoded,
/// since the speech model invents words for silence. Only the samples since the last cut are held.
/// </summary>
internal sealed class LivePieces : IDisposable
{
    private readonly Func<float[], CancellationToken, Task<string>> _decode;
    private readonly Action<int, string>? _pieceDone;
    private readonly PauseCutter _cutter;
    private readonly Channel<CutPiece> _queue = Channel.CreateUnbounded<CutPiece>(new UnboundedChannelOptions { SingleReader = true });
    private readonly CancellationTokenSource _stop = new();
    private readonly object _lock = new();

    // The samples since the last cut, and where the first of them sits in the whole recording.
    private float[] _tail = new float[16000 * 4];
    private int _tailCount;
    private long _tailStart;

    private long _heard;
    private int _cuts;
    private bool _finished;
    private Task<List<string>?>? _worker;

    /// <param name="decode">The speech model's text for one piece of 16 kHz samples.</param>
    /// <param name="rules">Where pieces may be cut.</param>
    /// <param name="pieceDone">Told each piece's text as soon as it is decoded, with its place in
    /// order; called on the worker.</param>
    public LivePieces(Func<float[], CancellationToken, Task<string>> decode, CutRules rules, Action<int, string>? pieceDone = null)
    {
        _decode = decode;
        _pieceDone = pieceDone;
        _cutter = new PauseCutter(rules);
    }

    /// <summary>How many samples were fed before the release.</summary>
    public long Heard => Interlocked.Read(ref _heard);

    /// <summary>The next samples of the recording; a piece they finish starts decoding at once.
    /// Called on the capture thread. Ignored once finished or disposed.</summary>
    public void Feed(ReadOnlySpan<float> samples)
    {
        lock (_lock)
        {
            if (_finished || _stop.IsCancellationRequested)
            {
                return;
            }

            Append(samples);
            Interlocked.Add(ref _heard, samples.Length);
            foreach (PieceEnd cut in _cutter.Add(samples))
            {
                Queue(new CutPiece(TakeTail(upTo: (int)(cut.Position - _tailStart)), cut.HasSpeech));
                _tailStart = cut.Position;
                _cuts++;
            }
        }
    }

    /// <summary>
    /// The recording is over: the samples since the last cut are the last piece. Returns every
    /// piece's text in order once all are decoded, or null when one could not be decoded (the
    /// caller then transcribes the whole clip).
    /// </summary>
    public async Task<IReadOnlyList<string>?> FinishAsync(CancellationToken cancellationToken)
    {
        Task<List<string>?> worker;
        lock (_lock)
        {
            if (!_finished)
            {
                _finished = true;
                if (_tailCount > 0)
                {
                    // A recording that was never cut is decoded whatever it holds, as a whole clip is.
                    Queue(new CutPiece(TakeTail(upTo: _tailCount), _cutter.TailHasSpeech || _cuts == 0));
                }

                _queue.Writer.TryComplete();
            }

            worker = _worker ??= Task.Run(DecodeQueueAsync);
        }

        return await worker.WaitAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Caller holds the lock. The worker starts with the first piece.</summary>
    private void Queue(CutPiece piece)
    {
        _queue.Writer.TryWrite(piece);
        _worker ??= Task.Run(DecodeQueueAsync);
    }

    private async Task<List<string>?> DecodeQueueAsync()
    {
        var texts = new List<string>();
        bool failed = false;
        try
        {
            await foreach (CutPiece piece in _queue.Reader.ReadAllAsync(_stop.Token).ConfigureAwait(false))
            {
                if (failed)
                {
                    continue; // the result is already untrusted; let the queue drain
                }

                try
                {
                    string text = piece.HasSpeech ? await _decode(piece.Samples, _stop.Token).ConfigureAwait(false) : string.Empty;
                    texts.Add(text);
                    _pieceDone?.Invoke(texts.Count - 1, text);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    SimpleFileLogger.LogError("LivePiece", ex);
                    failed = true;
                }
            }
        }
        catch (OperationCanceledException) when (_stop.IsCancellationRequested)
        {
            return null;
        }

        return failed ? null : texts;
    }

    private void Append(ReadOnlySpan<float> samples)
    {
        if (_tailCount + samples.Length > _tail.Length)
        {
            Array.Resize(ref _tail, Math.Max(_tail.Length * 2, _tailCount + samples.Length));
        }

        samples.CopyTo(_tail.AsSpan(_tailCount));
        _tailCount += samples.Length;
    }

    /// <summary>The first <paramref name="upTo"/> held samples, which leave the hold.</summary>
    private float[] TakeTail(int upTo)
    {
        float[] piece = _tail[..upTo];
        Array.Copy(_tail, upTo, _tail, 0, _tailCount - upTo);
        _tailCount -= upTo;
        return piece;
    }

    public void Dispose()
    {
        lock (_lock)
        {
            _stop.Cancel();
            _queue.Writer.TryComplete();
        }
    }
}
