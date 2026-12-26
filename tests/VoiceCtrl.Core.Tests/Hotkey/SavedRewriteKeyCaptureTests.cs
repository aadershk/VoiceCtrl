using VoiceCtrl.Core.Config;
using VoiceCtrl.Core.Hotkey;
using VoiceCtrl.Core.Interop;
using VoiceCtrl.Core.Rewrite;
using Xunit;

namespace VoiceCtrl.Core.Tests.Hotkey;

/// <summary>4.1 · 19: a Saved rewrite's key is an ordinary shortcut that is none of the other keys,
/// and the other keys can't take a Saved rewrite's.</summary>
public class SavedRewriteKeyCaptureTests
{
    private const int VkA = 0x41;
    private const int VkK = 0x4B;
    private const int VkP = 0x50;
    private const int VkV = 0x56;

    private static readonly DictationSection Defaults = new();

    private static KeyCaptureStep Press(KeyCapture capture, params int[] vks)
    {
        foreach (int vk in vks)
        {
            capture.KeyDown(vk);
        }

        KeyCaptureStep step = new(KeyCaptureStatus.Waiting);
        for (int i = vks.Length - 1; i >= 0; i--)
        {
            step = capture.KeyUp(vks[i]);
        }

        return step;
    }

    private static KeyCaptureStep PressForRewrite(int? index, params int[] vks) =>
        Press(new KeyCapture(KeyCaptureTarget.SavedRewrite, Defaults, index), vks);

    [Fact]
    public void AFreeChord_IsHandedBack_AndNothingIsSaved()
    {
        KeyCaptureStep step = PressForRewrite(null, NativeMethods.VK_LCONTROL, NativeMethods.VK_LMENU, VkK);

        Assert.Equal(KeyCaptureStatus.Done, step.Status);
        Assert.Equal(["Ctrl", "Alt", "K"], step.Chord!.Chips);
        Assert.Same(Defaults, step.Result);
    }

    [Fact]
    public void AnotherSavedRewritesKey_IsRefusedByName()
    {
        KeyCaptureStep step = PressForRewrite(1, NativeMethods.VK_LWIN, NativeMethods.VK_LMENU, VkP);

        Assert.Equal(KeyCapture.IsSavedRewriteHint("Polish"), step.Hint);
    }

    [Fact]
    public void ItsOwnKey_MayBeChosenAgain()
    {
        KeyCaptureStep step = PressForRewrite(0, NativeMethods.VK_RWIN, NativeMethods.VK_RMENU, VkP);

        Assert.Equal(KeyCaptureStatus.Done, step.Status);
        Assert.True(step.Chord!.SameChord(SavedRewrite.Polish.Key!));
    }

    [Fact]
    public void PasteAgainsKey_IsRefused()
    {
        Assert.Equal(KeyCapture.IsPasteAgainHint, PressForRewrite(null, NativeMethods.VK_LCONTROL, NativeMethods.VK_LSHIFT, VkV).Hint);
    }

    [Fact]
    public void ThePasteShortcutAndAPlainKey_AreRefused()
    {
        Assert.Equal(KeyCapture.IsPasteHint, PressForRewrite(null, NativeMethods.VK_LCONTROL, VkV).Hint);
        Assert.Equal(KeyCapture.PasteAgainHint, PressForRewrite(null, VkK).Hint);
        Assert.Equal(KeyCapture.PasteAgainHint, PressForRewrite(null, NativeMethods.VK_LSHIFT, VkK).Hint);
    }

    [Fact]
    public void TheTriggerKey_IsRefused()
    {
        DictationSection current = Defaults with
        {
            Hotkeys = Defaults.Hotkeys with
            {
                TriggerEnabled = true,
                TriggerMode = HotkeySettings.TriggerModeCombination,
                ComboVks = [NativeMethods.VK_LMENU, VkK],
                ComboLabels = ["Left Alt", "K"],
            },
        };

        KeyCaptureStep step = Press(new KeyCapture(KeyCaptureTarget.SavedRewrite, current), NativeMethods.VK_RMENU, VkK);

        Assert.Equal(KeyCapture.IsTriggerKeyHint, step.Hint);
    }

    [Fact]
    public void TheRewriteKey_IsRefused()
    {
        DictationSection current = Defaults with
        {
            Hotkeys = Defaults.Hotkeys with { RewriteVks = [NativeMethods.VK_LCONTROL, VkK], RewriteLabels = ["Left Ctrl", "K"] },
        };

        KeyCaptureStep step = Press(new KeyCapture(KeyCaptureTarget.SavedRewrite, current), NativeMethods.VK_LCONTROL, VkK);

        Assert.Equal(KeyCapture.IsRewriteKeyHint, step.Hint);
    }

    [Fact]
    public void PasteAgain_CantTakeASavedRewritesKey()
    {
        KeyCaptureStep step = Press(new KeyCapture(KeyCaptureTarget.PasteAgain, Defaults), NativeMethods.VK_LWIN, NativeMethods.VK_LMENU, VkA);

        Assert.Equal(KeyCapture.IsSavedRewriteHint("AI prompt"), step.Hint);
    }

    [Fact]
    public void TheTriggerAndRewriteKeys_CantTakeASavedRewritesKey()
    {
        KeyCaptureStep trigger = Press(new KeyCapture(KeyCaptureTarget.TriggerKey, Defaults), NativeMethods.VK_LWIN, NativeMethods.VK_LMENU, VkP);
        KeyCaptureStep rewrite = Press(new KeyCapture(KeyCaptureTarget.RewriteKey, Defaults), NativeMethods.VK_LWIN, NativeMethods.VK_LMENU, VkP);

        Assert.Equal(KeyCapture.IsSavedRewriteHint("Polish"), trigger.Hint);
        Assert.Equal(KeyCapture.IsSavedRewriteHint("Polish"), rewrite.Hint);
    }

    [Fact]
    public void ARemovedSavedRewritesKey_IsFreeAgain()
    {
        DictationSection current = Defaults with { SavedRewrites = [] };

        KeyCaptureStep step = Press(new KeyCapture(KeyCaptureTarget.PasteAgain, current), NativeMethods.VK_LWIN, NativeMethods.VK_LMENU, VkP);

        Assert.Equal(KeyCaptureStatus.Done, step.Status);
    }
}
