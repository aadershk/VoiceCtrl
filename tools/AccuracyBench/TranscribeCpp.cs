using System.Runtime.InteropServices;

namespace VoiceCtrl.Tools.AccuracyBench;

/// <summary>
/// Handy's speech engine, transcribe.cpp 0.4.0 (MIT), called through its C API (4.1 · 34). The DLLs
/// are the release bundle <c>transcribe-native-0.4.0-windows-x86_64-cpu-vulkan</c>, the same
/// <c>transcribe.dll</c> Handy 0.10.0 ships, kept in <c>%LOCALAPPDATA%\VoiceCtrlBench\tcpp-0.4.0</c>
/// (or VOICECTRL_BENCH_TCPP). Bench only: it answers whether the engine is worth adopting, and doubles
/// as the spike for how a C# client would call it.
/// </summary>
/// <remarks>
/// Every params struct is filled by the library's own <c>*_init()</c>, then only the fields the bench
/// needs are set; each struct's size is checked against <c>transcribe_abi_struct_size</c> before
/// use, so a layout mismatch fails loudly instead of corrupting memory.
/// </remarks>
internal sealed class TranscribeCppEngine : IDisposable
{
    private const string Dll = "transcribe";
    private const uint MaskCpu = 0x1;
    private const uint MaskVulkan = 0x4;

    private static readonly object InitLock = new();
    private static bool _initialized;
    private static bool _logInit;

    // Held for the life of the process: the library keeps the pointer.
    private static readonly LogCallback Log = OnLog;

    private IntPtr _model;
    private IntPtr _session;

    /// <summary>Loads <paramref name="ggufPath"/> on the CPU (or Vulkan when <paramref name="gpu"/>)
    /// with a session of <paramref name="threads"/> threads; 0 lets the library use every logical CPU, as Handy does.</summary>
    public TranscribeCppEngine(string ggufPath, int threads, bool gpu = false)
    {
        InitBackends(gpu);
        IntPtr loadParams = IntPtr.Zero;
        Check(transcribe_model_load_file(ggufPath, loadParams, out _model), "load " + Path.GetFileName(ggufPath));

        var session = new SessionParams();
        transcribe_session_params_init(ref session);
        session.NThreads = threads;
        Check(transcribe_session_init(_model, ref session, out _session), "session");
        Backend = Marshal.PtrToStringUTF8(transcribe_model_backend(_model)) ?? "?";
        Threads = threads;
    }

    /// <summary>The backend the model landed on ("CPU", "Vulkan0", ...).</summary>
    public string Backend { get; }

    public int Threads { get; }

    public static string Version => Marshal.PtrToStringUTF8(transcribe_version()) ?? "?";

    /// <summary>One batch decode of 16 kHz mono samples; <paramref name="vocabulary"/> goes to models
    /// that take custom terms (Whisper here; Parakeet ignores it with a warning, so it is not sent).</summary>
    public string Run(float[] samples, IReadOnlyList<string>? vocabulary = null)
    {
        if (samples.Length == 0)
        {
            return string.Empty;
        }

        var run = NewRunParams();
        using var terms = new Utf8Array(vocabulary ?? []);
        run.Vocabulary = terms.Pointer;
        run.NVocabulary = terms.Count;
        Check(transcribe_run(_session, samples, samples.Length, ref run), "run");
        return Marshal.PtrToStringUTF8(transcribe_full_text(_session)) ?? string.Empty;
    }

    /// <summary>Starts a stream (Parakeet Unified's buffered streaming, the family defaults Handy uses).</summary>
    public void StreamBegin()
    {
        var run = NewRunParams();
        var stream = new StreamParams();
        transcribe_stream_params_init(ref stream);
        CheckSize(stream, 3, "stream params");
        Check(transcribe_stream_begin(_session, ref run, ref stream), "stream begin");
    }

    public void StreamFeed(float[] samples) => Check(transcribe_stream_feed(_session, samples, samples.Length, IntPtr.Zero), "stream feed");

    /// <summary>Flushes the stream and returns its whole text.</summary>
    public string StreamFinalize()
    {
        Check(transcribe_stream_finalize(_session, IntPtr.Zero), "stream finalize");
        string text = Marshal.PtrToStringUTF8(transcribe_full_text(_session)) ?? string.Empty;
        transcribe_stream_reset(_session);
        return text;
    }

    private static RunParams NewRunParams()
    {
        var run = new RunParams();
        transcribe_run_params_init(ref run);
        CheckSize(run, 2, "run params");

        // VoiceCtrl never uses timestamps; asking for none keeps the decode to what the app would pay for.
        run.Timestamps = 0;
        return run;
    }

    /// <summary>Registers the backends once per process. CPU only unless asked: a backend outside the
    /// mask is never opened, so no GPU driver code runs.</summary>
    private static void InitBackends(bool gpu)
    {
        lock (InitLock)
        {
            if (_initialized)
            {
                return;
            }

            string directory = Environment.GetEnvironmentVariable("VOICECTRL_BENCH_TCPP") is { Length: > 0 } custom
                ? custom
                : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "VoiceCtrlBench", "tcpp-0.4.0");
            NativeLibrary.SetDllImportResolver(typeof(TranscribeCppEngine).Assembly, (name, _, _) =>
                name == Dll ? NativeLibrary.Load(Path.Combine(directory, "transcribe.dll")) : IntPtr.Zero);

            _logInit = true;
            transcribe_log_set(Log, IntPtr.Zero);

            var init = new BackendInitParams();
            transcribe_backend_init_params_init(ref init);
            CheckSize(init, 15, "backend params");
            IntPtr artifactDirectory = Marshal.StringToCoTaskMemUTF8(directory);
            try
            {
                init.ArtifactDir = artifactDirectory;
                init.AllowedBackends = gpu ? MaskCpu | MaskVulkan : MaskCpu;
                Check(transcribe_init_backends_ex(ref init), "init backends");
            }
            finally
            {
                Marshal.FreeCoTaskMem(artifactDirectory);
            }

            var session = new SessionParams();
            CheckSize(session, 1, "session params");
            _logInit = false;
            _initialized = true;
        }
    }

    private static void CheckSize<T>(T value, int which, string what)
        where T : struct
    {
        long expected = (long)transcribe_abi_struct_size(which);
        int actual = Marshal.SizeOf(value);
        if (expected != actual)
        {
            throw new InvalidOperationException($"transcribe.cpp {what}: the library says {expected} bytes, the binding has {actual}.");
        }
    }

    private static void Check(int status, string what)
    {
        if (status != 0)
        {
            throw new InvalidOperationException($"transcribe.cpp {what} failed: {Marshal.PtrToStringUTF8(transcribe_status_string(status))} ({status})");
        }
    }

    /// <summary>Warnings and errors to the console; the device summary too, while the backends register.</summary>
    private static void OnLog(int level, IntPtr message, IntPtr userData)
    {
        const int info = 1, warn = 2, error = 3;
        if (level is warn or error || _logInit && level == info)
        {
            Console.Error.Write("[tcpp] " + Marshal.PtrToStringUTF8(message));
        }
    }

    public void Dispose()
    {
        if (_session != IntPtr.Zero)
        {
            transcribe_session_free(_session);
            _session = IntPtr.Zero;
        }

        if (_model != IntPtr.Zero)
        {
            transcribe_model_free(_model);
            _model = IntPtr.Zero;
        }
    }

    /// <summary>A UTF-8 string array for the C side, freed with the run.</summary>
    private sealed class Utf8Array : IDisposable
    {
        private readonly IntPtr[] _strings;

        public Utf8Array(IReadOnlyList<string> values)
        {
            _strings = values.Select(Marshal.StringToCoTaskMemUTF8).ToArray();
            Count = _strings.Length;
            if (Count > 0)
            {
                Pointer = Marshal.AllocCoTaskMem(IntPtr.Size * Count);
                Marshal.Copy(_strings, 0, Pointer, Count);
            }
        }

        public IntPtr Pointer { get; }

        public int Count { get; }

        public void Dispose()
        {
            foreach (IntPtr value in _strings)
            {
                Marshal.FreeCoTaskMem(value);
            }

            if (Pointer != IntPtr.Zero)
            {
                Marshal.FreeCoTaskMem(Pointer);
            }
        }
    }

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate void LogCallback(int level, IntPtr message, IntPtr userData);

    [StructLayout(LayoutKind.Sequential)]
    private struct BackendInitParams
    {
        public ulong StructSize;
        public IntPtr ArtifactDir;
        public uint AllowedBackends;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SessionParams
    {
        public ulong StructSize;
        public int NThreads;
        public int KvType;
        public int NCtx;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RunParams
    {
        public ulong StructSize;
        public int Task;
        public int Timestamps;
        public int Pnc;
        public int Itn;
        public int Diarize;
        public IntPtr Language;
        public IntPtr TargetLanguage;
        [MarshalAs(UnmanagedType.U1)] public bool KeepSpecialTags;
        public IntPtr Family;
        public int SpecKDrafts;
        public IntPtr Vocabulary;
        public int NVocabulary;
        public IntPtr Prompt;
        public IntPtr Prefix;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct StreamParams
    {
        public ulong StructSize;
        public IntPtr Family;
        public int CommitPolicy;
        public uint StablePrefixAgreementN;
    }

    [DllImport(Dll)] private static extern IntPtr transcribe_version();
    [DllImport(Dll)] private static extern IntPtr transcribe_status_string(int status);
    [DllImport(Dll)] private static extern UIntPtr transcribe_abi_struct_size(int which);
    [DllImport(Dll)] private static extern void transcribe_log_set(LogCallback callback, IntPtr userData);
    [DllImport(Dll)] private static extern void transcribe_backend_init_params_init(ref BackendInitParams parameters);
    [DllImport(Dll)] private static extern int transcribe_init_backends_ex(ref BackendInitParams parameters);
    [DllImport(Dll)] private static extern int transcribe_model_load_file([MarshalAs(UnmanagedType.LPUTF8Str)] string path, IntPtr parameters, out IntPtr model);
    [DllImport(Dll)] private static extern IntPtr transcribe_model_backend(IntPtr model);
    [DllImport(Dll)] private static extern void transcribe_model_free(IntPtr model);
    [DllImport(Dll)] private static extern void transcribe_session_params_init(ref SessionParams parameters);
    [DllImport(Dll)] private static extern int transcribe_session_init(IntPtr model, ref SessionParams parameters, out IntPtr session);
    [DllImport(Dll)] private static extern void transcribe_session_free(IntPtr session);
    [DllImport(Dll)] private static extern void transcribe_run_params_init(ref RunParams parameters);
    [DllImport(Dll)] private static extern int transcribe_run(IntPtr session, float[] pcm, int samples, ref RunParams parameters);
    [DllImport(Dll)] private static extern IntPtr transcribe_full_text(IntPtr session);
    [DllImport(Dll)] private static extern void transcribe_stream_params_init(ref StreamParams parameters);
    [DllImport(Dll)] private static extern int transcribe_stream_begin(IntPtr session, ref RunParams run, ref StreamParams stream);
    [DllImport(Dll)] private static extern int transcribe_stream_feed(IntPtr session, float[] pcm, int samples, IntPtr update);
    [DllImport(Dll)] private static extern int transcribe_stream_finalize(IntPtr session, IntPtr update);
    [DllImport(Dll)] private static extern void transcribe_stream_reset(IntPtr session);
}
