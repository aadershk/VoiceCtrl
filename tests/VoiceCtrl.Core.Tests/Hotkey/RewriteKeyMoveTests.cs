using VoiceCtrl.Core.Hotkey;
using VoiceCtrl.Core.Interop;

namespace VoiceCtrl.Core.Tests.Hotkey;

/// <summary>4.1 moved the default Rewrite keys to Win + Alt and tells a 4.0 user once (4.1 · 43).</summary>
public sealed class RewriteKeyMoveTests
{
    private static readonly HotkeySettings Default = new();

    [Theory]
    [InlineData("4.0.3", true)]
    [InlineData("4.0.0-rc.4", true)]
    [InlineData("4.1.0", false)]
    [InlineData("4.1.0-rc.1", false)]
    [InlineData(null, false)]
    [InlineData("not a version", false)]
    public void TellsOnlyAnInstallLastRunBefore41(string? lastRunVersion, bool tell) =>
        Assert.Equal(tell, RewriteKeyMove.ShouldTell(Default, lastRunVersion));

    [Fact]
    public void ChosenKeys_AreTheirs_SoNothingMovedForThem() =>
        Assert.False(RewriteKeyMove.ShouldTell(Default with { RewriteVks = [NativeMethods.VK_LCONTROL, NativeMethods.VK_LSHIFT] }, "4.0.3"));

    [Fact]
    public void RemovedRewriteKeys_StayOff_AndNothingIsSaid() =>
        Assert.False(RewriteKeyMove.ShouldTell(Default with { RewriteEnabled = false }, "4.0.3"));

    [Fact]
    public void AlreadyFlagged_IsNotFlaggedAgain() =>
        Assert.False(RewriteKeyMove.ShouldTell(Default with { TellRewriteKeyMoved = true }, "4.0.3"));

    [Fact]
    public void TheDefault_IsWinAlt() =>
        Assert.Equal(["Left Win", "Left Alt"], Default.RewriteChips);
}
