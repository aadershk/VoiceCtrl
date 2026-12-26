using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using NAudio.CoreAudioApi;
using NAudio.Utils;
using NAudio.Wave;
using VoiceCtrl.Core.Logging;

namespace VoiceCtrl.Core.Audio;

/// <summary>
/// Captures microphone audio via WASAPI at the device's native format, then resamples the
/// complete clip to 16-bit/16kHz/mono once recording stops. Recording itself is just an append, so
/// it can't glitch. While something listens to <see cref="Samples"/>, a live 16 kHz copy is made
/// as the audio arrives too (4.1 · 16), so Offline can transcribe while the person talks; the
/// finished clip is still the one resampled whole. The capture client is kept set up, stopped, between
/// recordings, so the next one starts in about 3 ms instead of about 90 ms and a word said as the key
/// goes down is kept (4.1 · 46); a Bluetooth microphone is let go after each recording as before, so
/// the headset doesn't stay in its call mode.
/// </summary>
public sealed class WasapiAudioRecorder : IAudioRecorder, IDisposable
{
    private const int TargetSampleRate = 16000;
    private const int TargetBits = 16;
    private const int TargetChannels = 1;

    /// <summary>WASAPI delivers buffers every ~10ms. Sampling the level every 50ms is four fewer
    /// passes over the audio per emission and still faster than the eye resolves.</summary>
    private const int LevelIntervalMs = 50;

    // DEVPKEY_Device_EnumeratorName: "BTHHFENUM" for a Bluetooth headset's microphone.
    private static readonly PropertyKey EnumeratorName = new(new Guid("a45c254e-df1c-4efd-8020-67d146a850e0"), 24);

    // NAudio keeps its client private and never resets it: a stopped client still holds the last 60-70 ms
    // of the previous recording, which the next start would deliver first (4.1 · 46).
    private static readonly FieldInfo? AudioClientField = typeof(WasapiCapture).GetField("audioClient", BindingFlags.NonPublic | BindingFlags.Instance);

    // Sets the client up without starting it, which NAudio otherwise does only inside StartRecording (4.1 · 73).
    private static readonly MethodInfo? InitializeMethod = typeof(WasapiCapture).GetMethod("InitializeCaptureDevice", BindingFlags.NonPublic | BindingFlags.Instance, Type.EmptyTypes);

    private readonly Func<string?> _deviceId;
    private WasapiCapture? _capture;

    // The device _capture records from while it is kept between recordings; null: let go at the stop.
    private volatile string? _keptDeviceId;
    private MemoryStream? _rawBuffer;
    private WaveFileWriter? _rawWriter;
    private TaskCompletionSource<bool>? _stoppedTcs;
    private DateTime _startedAtUtc;
    private bool _sourceIsFloat;
    private int _sourceBitsPerSample;
    private long _lastLevelTick;
    private volatile bool _stopRequested;
    private WaveFormat? _captureFormat;
    private SpeechRateConverter? _liveConverter;
    private bool _liveFailed;

    // Whether the last word is still sounding (4.1 · 61), fed on the capture thread and read at the
    // release; _tailEnded is set while a stop waits for it.
    private readonly object _tailLock = new();
    private SpeechTail? _tail;
    private TaskCompletionSource? _tailEnded;

    /// <param name="deviceId">Read at each start: the microphone chosen in Settings while it is
    /// connected, or null for the Windows default.</param>
    public WasapiAudioRecorder(Func<string?> deviceId)
    {
        _deviceId = deviceId;
    }

    public bool IsRecording { get; private set; }

    /// <summary>
    /// Microphone level, 0..1, roughly 20 times a second while recording. Raised on the WASAPI
    /// capture thread, so a UI subscriber has to marshal it itself. Emitted only while a handler
    /// is attached, so the cost is zero when nothing is listening.
    /// </summary>
    public event Action<float>? LevelChanged;

    /// <summary>
    /// The device stopped delivering audio on its own while recording (unplugged, disabled, taken
    /// over): WASAPI ended the capture, nobody asked it to. Raised on the capture thread, so the
    /// subscriber has to marshal it. Not raised for a stop that <see cref="StopAsync"/> asked for.
    /// </summary>
    public event Action? Faulted;

    /// <summary>The recording as 16 kHz mono samples, in order, while a handler is attached. Raised on
    /// the capture thread. Attach before <see cref="Start"/>: a handler attached later misses the
    /// start, and the Dictation is then transcribed whole after the release.</summary>
    public event Action<float[]>? Samples;

    public void Start()
    {
        if (IsRecording)
        {
            return;
        }

        _capture = OpenCapture(CaptureDevices.Open(_deviceId()));
        _rawBuffer = new MemoryStream();
        _rawWriter = new WaveFileWriter(new IgnoreDisposeStream(_rawBuffer), _capture.WaveFormat);
        _stoppedTcs = new TaskCompletionSource<bool>();
        _stopRequested = false;

        // Resolved once here rather than per buffer: it cannot change mid-recording, and the
        // WaveFormatExtensible unwrap below is the expensive part of asking.
        WaveFormat captureFormat = _capture.WaveFormat;
        _sourceIsFloat = SpeechRateConverter.IsFloatEncoded(captureFormat);
        _sourceBitsPerSample = captureFormat.BitsPerSample;
        _lastLevelTick = 0;
        _captureFormat = captureFormat;
        _liveConverter = null;
        _liveFailed = false;
        lock (_tailLock)
        {
            _tail = new SpeechTail(captureFormat);
            _tailEnded = null;
        }

        _startedAtUtc = DateTime.UtcNow;
        IsRecording = true;
        _capture.StartRecording();
    }

    /// <summary>The client kept from the last recording while it is for the device this one uses and
    /// still works, emptied; otherwise a new one. Read at each start: the device chosen or the Windows
    /// default may have changed since.</summary>
    private WasapiCapture OpenCapture(MMDevice device)
    {
        if (_capture is not null && _keptDeviceId == device.ID && TryReset(_capture))
        {
            device.Dispose();
            return _capture;
        }

        ReleaseCapture();
        var capture = new WasapiCapture(device);
        capture.DataAvailable += OnDataAvailable;
        capture.RecordingStopped += OnRecordingStopped;
        _keptDeviceId = IsBluetooth(device) ? null : device.ID;
        return capture;
    }

    /// <summary>True when the kept client could be emptied: it works, and the next start delivers
    /// only new audio. False for a device that went away or changed format since.</summary>
    private static bool TryReset(WasapiCapture capture)
    {
        try
        {
            if (AudioClientField?.GetValue(capture) is not AudioClient client)
            {
                return false;
            }

            client.Reset();
            return true;
        }
        catch (COMException ex)
        {
            SimpleFileLogger.LogInfo($"Microphone: the kept capture no longer works (0x{ex.HResult:X8}); opening it afresh.");
            return false;
        }
    }

    /// <summary>
    /// Sets the capture client up ahead of the first recording, stopped, as one is kept between
    /// recordings (4.1 · 46): opening it afresh made the first press after a start show the pill
    /// 0.2–0.4 s late and clip a word said with the press (4.1 · 73). Nothing is recorded and the
    /// microphone stays off until <see cref="Start"/>. Not for a Bluetooth headset, which would switch
    /// to its call mode. Call on the thread that starts recordings. Never throws: a microphone that
    /// can't be set up now is opened at the press, as before.
    /// </summary>
    public void Prepare()
    {
        if (IsRecording || _capture is not null || !CanReset || InitializeMethod is null)
        {
            return;
        }

        try
        {
            MMDevice device = CaptureDevices.Open(_deviceId());
            if (IsBluetooth(device))
            {
                device.Dispose();
                return;
            }

            _capture = OpenCapture(device);
            InitializeMethod.Invoke(_capture, null);
        }
        catch (Exception ex) when (ex is COMException or TargetInvocationException or InvalidOperationException)
        {
            ReleaseCapture();
            SimpleFileLogger.LogInfo($"Microphone: not set up ahead of the first Dictation ({(ex.InnerException ?? ex).Message}); it opens at the press.");
        }
    }

    /// <summary>True when NAudio still has the private client this recorder empties; a test holds the
    /// NAudio version to it. Without it every recording opens the microphone afresh, as before.</summary>
    internal static bool CanReset => AudioClientField?.FieldType == typeof(AudioClient);

    /// <summary>True when NAudio can still set a client up without starting it (<see cref="Prepare"/>);
    /// a test holds the NAudio version to it.</summary>
    internal static bool CanPrepare => InitializeMethod is not null;

    private static bool IsBluetooth(MMDevice device)
    {
        try
        {
            PropertyStore properties = device.Properties;
            return properties.Contains(EnumeratorName) && properties[EnumeratorName].Value is string name &&
                   name.StartsWith("BTH", StringComparison.OrdinalIgnoreCase);
        }
        catch (COMException)
        {
            return true; // unknown: let it go after each recording, as before
        }
    }

    private void OnDataAvailable(object? sender, WaveInEventArgs e)
    {
        _rawWriter?.Write(e.Buffer, 0, e.BytesRecorded);
        ForwardLiveSamples(e.Buffer.AsSpan(0, e.BytesRecorded));
        lock (_tailLock)
        {
            _tail?.Feed(e.Buffer.AsSpan(0, e.BytesRecorded));
            if (_tail is { Ended: true })
            {
                _tailEnded?.TrySetResult();
            }
        }

        Action<float>? handler = LevelChanged;
        if (handler is null)
        {
            return;
        }

        long now = Environment.TickCount64;
        if (now - _lastLevelTick < LevelIntervalMs)
        {
            return;
        }

        _lastLevelTick = now;
        handler(AudioLevelMeter.ComputeLevel(
            e.Buffer.AsSpan(0, e.BytesRecorded), _sourceIsFloat, _sourceBitsPerSample));
    }

    /// <summary>The live copy for <see cref="Samples"/>. A failure here (an unknown format, a listener
    /// that throws) ends the live copy for this recording only: the clip itself is untouched, and the
    /// Dictation is transcribed whole after the release.</summary>
    private void ForwardLiveSamples(ReadOnlySpan<byte> buffer)
    {
        Action<float[]>? listener = Samples;
        if (listener is null || _liveFailed || _captureFormat is null)
        {
            return;
        }

        try
        {
            _liveConverter ??= new SpeechRateConverter(_captureFormat);
            float[] samples = _liveConverter.Convert(buffer);
            if (samples.Length > 0)
            {
                listener(samples);
            }
        }
        catch (Exception ex)
        {
            _liveFailed = true;
            SimpleFileLogger.LogError("LiveSamples", ex);
        }
    }

    private void OnRecordingStopped(object? sender, StoppedEventArgs e)
    {
        _stoppedTcs?.TrySetResult(true);
        if (e.Exception is not null || !_stopRequested)
        {
            _keptDeviceId = null;
            Faulted?.Invoke();
        }
    }

    /// <summary>
    /// Stops recording and returns the captured audio resampled to 16-bit/16kHz/mono WAV bytes.
    /// </summary>
    public async Task<AudioClip> StopAsync()
    {
        if (!IsRecording || _capture is null || _rawWriter is null || _rawBuffer is null || _stoppedTcs is null)
        {
            throw new InvalidOperationException("Not currently recording.");
        }

        await KeepListeningWhileSoundingAsync().ConfigureAwait(true);
        TimeSpan duration = DateTime.UtcNow - _startedAtUtc;

        _stopRequested = true;
        _capture.StopRecording();
        // NAudio's StopRecording() call can return before the last buffers are flushed;
        // RecordingStopped is the actual completion signal.
        await _stoppedTcs.Task.ConfigureAwait(true);

        _rawWriter.Flush();
        WaveFormat rawFormat = _capture.WaveFormat;
        byte[] rawWavBytes = _rawBuffer.ToArray();

        EndRecording();
        IsRecording = false;

        // Off the caller's thread: this is the one genuinely CPU-bound step in stopping, and the
        // caller is the WPF dispatcher, which is also drawing the overlay's switch to Processing.
        // Small in absolute terms (measured at 11ms for a 6s clip and 82ms for a 43s one), but
        // it is a stall the user sees precisely when they are watching for a response.
        byte[] resampledWavBytes = await Task.Run(
            () => ResampleTo16BitMono16k(rawWavBytes, rawFormat)).ConfigureAwait(true);

        return new AudioClip(resampledWavBytes, duration);
    }

    /// <summary>A last word still sounding at the release keeps the microphone open until it ends, at
    /// most <see cref="SpeechTail.MaxWait"/> (4.1 · 61). One that had already ended stops at once, so
    /// nobody who had finished speaking waits longer.</summary>
    private async Task KeepListeningWhileSoundingAsync()
    {
        TaskCompletionSource ended;
        lock (_tailLock)
        {
            if (_tail is not { Ended: false })
            {
                return;
            }

            ended = _tailEnded = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        }

        long started = Environment.TickCount64;
        await Task.WhenAny(ended.Task, Task.Delay(SpeechTail.MaxWait)).ConfigureAwait(true);
        SimpleFileLogger.LogInfo($"Microphone: the last word was still sounding at the release; kept listening {Environment.TickCount64 - started} ms more.");
    }

    private static byte[] ResampleTo16BitMono16k(byte[] rawWavBytes, WaveFormat rawFormat)
    {
        var targetFormat = new WaveFormat(TargetSampleRate, TargetBits, TargetChannels);

        // Already in the target format (e.g. a device that natively captures at 16kHz mono
        // 16-bit): resampling would be a costly no-op, and MediaFoundationResampler doesn't
        // like being asked to "resample" to an identical format.
        if (rawFormat.SampleRate == TargetSampleRate && rawFormat.BitsPerSample == TargetBits
            && rawFormat.Channels == TargetChannels && rawFormat.Encoding == WaveFormatEncoding.Pcm)
        {
            return rawWavBytes;
        }

        using var rawStream = new MemoryStream(rawWavBytes);
        using var rawReader = new WaveFileReader(rawStream);
        using var resampler = new MediaFoundationResampler(rawReader, targetFormat)
        {
            ResamplerQuality = 60,
        };

        using var outBuffer = new MemoryStream();
        using (var writer = new WaveFileWriter(new IgnoreDisposeStream(outBuffer), targetFormat))
        {
            byte[] chunk = new byte[targetFormat.AverageBytesPerSecond];
            int bytesRead;
            while ((bytesRead = resampler.Read(chunk, 0, chunk.Length)) > 0)
            {
                writer.Write(chunk, 0, bytesRead);
            }
        }

        return outBuffer.ToArray();
    }

    /// <summary>The recording's buffers go; the capture client stays, stopped, unless it is not to be kept.</summary>
    private void EndRecording()
    {
        if (_keptDeviceId is null)
        {
            ReleaseCapture();
        }

        _rawWriter?.Dispose();
        _rawWriter = null;
        _rawBuffer = null;
        _stoppedTcs = null;
        lock (_tailLock)
        {
            _tail = null;
            _tailEnded = null;
        }
    }

    private void ReleaseCapture()
    {
        if (_capture is not null)
        {
            _capture.DataAvailable -= OnDataAvailable;
            _capture.RecordingStopped -= OnRecordingStopped;
            _capture.Dispose();
            _capture = null;
        }

        _keptDeviceId = null;
    }

    public void Dispose()
    {
        if (IsRecording && _capture is not null)
        {
            _stopRequested = true;
            _capture.StopRecording();
        }

        ReleaseCapture();
        EndRecording();
    }
}
