using VoiceCtrl.Core.Transcription;
using Xunit;

namespace VoiceCtrl.Core.Tests.Transcription;

/// <summary>4.1 · 66: the room memory leaves Smart cleanup. Critical under 5% free already (at least
/// 1 GB); nearly full under 10% (at least 2 GB) once the model is loaded.</summary>
public sealed class PcMemoryTests
{
    private const long Gigabyte = 1024L * 1024 * 1024;

    private static PcMemory Pc(double totalGb, double freeGb, double commitFreeGb = 30) =>
        new((long)(totalGb * Gigabyte), (long)(freeGb * Gigabyte), (long)(commitFreeGb * Gigabyte));

    [Theory]
    [InlineData(16, 12, 0, nameof(MemoryRoom.Enough))]
    [InlineData(16, 5.5, 4, nameof(MemoryRoom.NearlyFull))] // 1.5 GB left once loaded
    [InlineData(8, 2.3, 2.9, nameof(MemoryRoom.NearlyFull))] // a small PC with apps open: idle apps are paged out
    [InlineData(16, 0.9, 4, nameof(MemoryRoom.Critical))] // already paging hard
    [InlineData(24, 2.3, 0, nameof(MemoryRoom.NearlyFull))] // loaded, under 10% of 24 GB
    [InlineData(24, 1.1, 0, nameof(MemoryRoom.Critical))] // loaded, under 5% of 24 GB
    [InlineData(8, 1.5, 0, nameof(MemoryRoom.NearlyFull))] // the 1 GB floor, not 5% of 8 GB
    [InlineData(8, 0.9, 0, nameof(MemoryRoom.Critical))]
    public void Room_CountsTheModelBeingLoaded(double totalGb, double freeGb, double loadGb, string expected) =>
        Assert.Equal(Enum.Parse<MemoryRoom>(expected), Pc(totalGb, freeGb).RoomFor((long)(loadGb * Gigabyte)));

    /// <summary>Plenty of memory, but Windows can promise programs almost nothing more: loading
    /// the model is what would make programs crash.</summary>
    [Fact]
    public void LittleLeftToPromise_IsCritical() => Assert.Equal(MemoryRoom.Critical, Pc(16, 10, commitFreeGb: 4.5).RoomFor(4 * Gigabyte));
}
