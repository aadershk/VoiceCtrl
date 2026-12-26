namespace VoiceCtrl.Core.Transcription;

/// <summary>How much room the PC's memory leaves Smart cleanup (4.1 · 66).</summary>
internal enum MemoryRoom
{
    Enough,

    /// <summary>The model runs, and the pill warns once that cleanup may get lighter.</summary>
    NearlyFull,

    /// <summary>Running the model could hang the PC: it isn't started, a loaded one is let go when
    /// idle, and Dictations get the lighter cleanup until memory frees up.</summary>
    Critical,
}

/// <summary>The PC's memory at one moment.</summary>
/// <param name="FreeBytes">What Windows can hand out now: free memory plus its file cache.</param>
/// <param name="CommitFreeBytes">How much more Windows can promise programs before its commit
/// limit (memory plus page file); running out of that is when programs crash.</param>
internal readonly record struct PcMemory(long TotalBytes, long FreeBytes, long CommitFreeBytes)
{
    private const long Gigabyte = 1024L * 1024 * 1024;

    /// <summary>
    /// The room left for a model needing <paramref name="modelBytes"/> more (0 when it is loaded).
    /// Critical when under 5% of memory (at least 1 GB) is free already, where Windows is paging
    /// hard and a model on top stalls the PC, or when loading would leave as little that Windows can
    /// still promise programs, where they start to crash. Nearly full when under 10% (at least 2 GB)
    /// would be free once loaded: Windows makes room by paging idle apps out, so the model runs, but
    /// a small PC (Standard is for under 12 GB) is there most of the time, and refusing it would take
    /// Smart cleanup away from it.
    /// </summary>
    public MemoryRoom RoomFor(long modelBytes)
    {
        long criticalFloor = Math.Max(Gigabyte, TotalBytes / 20);
        long nearlyFullFloor = Math.Max(2 * Gigabyte, TotalBytes / 10);
        if (FreeBytes < criticalFloor || CommitFreeBytes - modelBytes < criticalFloor)
        {
            return MemoryRoom.Critical;
        }

        return FreeBytes - modelBytes < nearlyFullFloor ? MemoryRoom.NearlyFull : MemoryRoom.Enough;
    }

    public static PcMemory Now() => Setup.PcProfile.MemoryNow();
}
