using System.Runtime.InteropServices;
using VoiceCtrl.Core.Config;

namespace VoiceCtrl.Core.Setup;

/// <summary>
/// What this PC has that decides which Smart cleanup model it can carry (4.1 · 10): the memory
/// installed and the real CPU cores. Read once at start; neither changes while VoiceCtrl runs.
/// </summary>
/// <param name="MemoryBytes">The memory installed, as the PC's spec sheet says it ("8 GB"), not the
/// slightly smaller amount Windows can use: the 12 GB rule is about the spec.</param>
/// <param name="PhysicalCores">Real cores, not the hyper-threads Windows counts twice.</param>
public sealed record PcProfile(long MemoryBytes, int PhysicalCores)
{
    private const long Gigabyte = 1024L * 1024 * 1024;

    /// <summary>Whole gigabytes, rounded the way a spec sheet is ("16 GB" for 15.4 usable).</summary>
    public int MemoryGigabytes => (int)Math.Round(MemoryBytes / (double)Gigabyte);

    /// <summary>
    /// Threads for the speech model and for the language model's writing: one per real core, 2 to 8
    /// (research 41-03 option H). Half the logical CPUs, the 4.0 rule, left half the cores of a
    /// 4-core laptop without hyper-threading idle. More than 8 adds contention, not speed.
    /// </summary>
    public int ModelThreads => Math.Clamp(PhysicalCores, 2, 8);

    /// <summary>This PC, read from Windows. A sandbox run (Debug, <c>VOICECTRL_DATA_ROOT</c>) may
    /// set <c>VOICECTRL_FAKE_MEMORY_GB</c> to check what a smaller PC is offered.</summary>
    public static PcProfile Current { get; } = Read();

    private static PcProfile Read()
    {
        long memory = InstalledMemoryBytes();
        if (UserDataPaths.SandboxRoot is not null
            && int.TryParse(Environment.GetEnvironmentVariable("VOICECTRL_FAKE_MEMORY_GB"), out int fakeGigabytes)
            && fakeGigabytes > 0)
        {
            memory = fakeGigabytes * Gigabyte;
        }

        return new PcProfile(memory, PhysicalCoreCount());
    }

    private static long InstalledMemoryBytes()
    {
        try
        {
            if (GetPhysicallyInstalledSystemMemory(out ulong kilobytes) && kilobytes > 0)
            {
                return (long)kilobytes * 1024;
            }
        }
        catch (EntryPointNotFoundException)
        {
            // Not on this Windows build: what Windows can use is close enough.
        }

        MEMORYSTATUSEX status = new() { dwLength = (uint)Marshal.SizeOf<MEMORYSTATUSEX>() };
        return GlobalMemoryStatusEx(ref status) ? (long)status.ullTotalPhys : 16 * Gigabyte;
    }

    /// <summary>The PC's memory right now (4.1 · 66); a failed read counts as plenty, so it never
    /// stops a feature.</summary>
    internal static Transcription.PcMemory MemoryNow()
    {
        MEMORYSTATUSEX status = new() { dwLength = (uint)Marshal.SizeOf<MEMORYSTATUSEX>() };
        return GlobalMemoryStatusEx(ref status)
            ? new((long)status.ullTotalPhys, (long)status.ullAvailPhys, (long)status.ullAvailPageFile)
            : new(16 * Gigabyte, 16 * Gigabyte, 16 * Gigabyte);
    }

    /// <summary>Counts the processor-core records Windows reports; falls back to half the logical
    /// CPUs, the 4.0 assumption, if the call fails.</summary>
    private static int PhysicalCoreCount()
    {
        const int relationProcessorCore = 0;
        uint length = 0;
        GetLogicalProcessorInformationEx(relationProcessorCore, IntPtr.Zero, ref length);
        if (length == 0)
        {
            return Math.Max(1, Environment.ProcessorCount / 2);
        }

        IntPtr buffer = Marshal.AllocHGlobal((int)length);
        try
        {
            if (!GetLogicalProcessorInformationEx(relationProcessorCore, buffer, ref length))
            {
                return Math.Max(1, Environment.ProcessorCount / 2);
            }

            // Each record starts with its relationship (4 bytes) and its own size (4 bytes).
            int cores = 0;
            for (int offset = 0; offset < length;)
            {
                cores++;
                offset += Marshal.ReadInt32(buffer, offset + 4);
            }

            return Math.Max(1, cores);
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MEMORYSTATUSEX
    {
        public uint dwLength;
        public uint dwMemoryLoad;
        public ulong ullTotalPhys;
        public ulong ullAvailPhys;
        public ulong ullTotalPageFile;
        public ulong ullAvailPageFile;
        public ulong ullTotalVirtual;
        public ulong ullAvailVirtual;
        public ulong ullAvailExtendedVirtual;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetPhysicallyInstalledSystemMemory(out ulong totalMemoryInKilobytes);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GlobalMemoryStatusEx(ref MEMORYSTATUSEX buffer);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetLogicalProcessorInformationEx(int relationshipType, IntPtr buffer, ref uint returnedLength);
}
