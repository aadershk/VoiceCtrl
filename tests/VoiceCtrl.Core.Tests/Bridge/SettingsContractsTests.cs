using VoiceCtrl.Core.Bridge;
using VoiceCtrl.Core.Config;
using VoiceCtrl.Core.Hotkey;
using VoiceCtrl.Core.Interop;
using VoiceCtrl.Core.Rewrite;

namespace VoiceCtrl.Core.Tests.Bridge;

public class SettingsContractsTests
{
    [Fact]
    public void DictationView_Defaults_ShowCtrlLeftCtrlLeftWinAndCtrlShiftV()
    {
        DictationSettingsView view = DictationSettingsView.From(new DictationSection(), pasteAgainTaken: false);

        Assert.Null(view.MicrophoneId);
        Assert.Equal(["Ctrl"], view.Hotkey);
        Assert.Equal(["Left Ctrl", "Left Win"], view.TriggerKey);
        Assert.Equal(["Ctrl", "Shift", "V"], view.PasteAgain);
    }

    [Fact]
    public void DictationView_ListsTheSavedRewrites_WithTheirKeys_AndWhichOnesWindowsRefused()
    {
        var section = new DictationSection { SavedRewrites = [SavedRewrite.Polish, SavedRewrite.AiPrompt with { Key = null }] };

        DictationSettingsView view = DictationSettingsView.From(section, pasteAgainTaken: false, savedRewriteKeysTaken: [0, 1]);

        Assert.Equal(["Polish", "AI prompt"], view.SavedRewrites.Select(r => r.Name));
        Assert.Equal(["Win", "Alt"], view.SavedRewrites[0].Key!.Modifiers);
        Assert.Equal("P", view.SavedRewrites[0].Key!.KeyLabel);
        Assert.True(view.SavedRewrites[0].KeyTaken);
        Assert.Null(view.SavedRewrites[1].Key);
        Assert.False(view.SavedRewrites[1].KeyTaken);
    }

    [Fact]
    public void DictationView_ChordTriggerKey_IsItsTwoChips()
    {
        var section = new DictationSection
        {
            Hotkeys = new HotkeySettings
            {
                TriggerEnabled = true,
                TriggerMode = HotkeySettings.TriggerModeChord,
                ChordPrefix = "Left Alt",
                ChordSecondKeyVk = 0x20,
                ChordSecondKeyLabel = "Space",
            },
        };

        Assert.Equal(["Left Alt", "Space"], DictationSettingsView.From(section, false).TriggerKey);
    }

    [Fact]
    public void DictationView_FreshSettings_ShowTheTwoDefaults()
    {
        DictationSettingsView view = DictationSettingsView.From(new DictationSection(), false);

        Assert.Equal(["Left Ctrl", "Left Win"], view.TriggerKey);
        Assert.Equal(["Left Win", "Left Alt"], view.RewriteKey);
    }

    [Fact]
    public void DictationView_FlagsCtrlShiftRewriteKeysOnlyWhenSeveralInputLanguagesAreInstalled()
    {
        var section = new DictationSection
        {
            Hotkeys = new HotkeySettings { RewriteVks = [NativeMethods.VK_LCONTROL, NativeMethods.VK_LSHIFT], RewriteLabels = ["Left Ctrl", "Left Shift"] },
        };

        DictationSettingsView several = DictationSettingsView.From(section, false, multipleInputLanguages: true);
        DictationSettingsView one = DictationSettingsView.From(section, false, multipleInputLanguages: false);

        Assert.Contains("keyboard language", several.RewriteKeyConflict);
        Assert.Null(several.TriggerKeyConflict);
        Assert.Null(one.RewriteKeyConflict);
    }

    /// <summary>4.1 · 43: the default Rewrite keys (Win + Alt) clash with nothing.</summary>
    [Fact]
    public void DictationView_TheDefaultRewriteKeys_AreNeverFlagged() =>
        Assert.Null(DictationSettingsView.From(new DictationSection(), false, multipleInputLanguages: true).RewriteKeyConflict);

    [Fact]
    public void DictationView_RemovedTriggerKey_ShowsAsNotSet()
    {
        var section = new DictationSection { Hotkeys = new HotkeySettings { TriggerRemoved = true } };

        Assert.Null(DictationSettingsView.From(section, false).TriggerKey);
    }

    [Fact]
    public void KeyCaptureTarget_TravelsAsCamelCase()
    {
        string json = System.Text.Json.JsonSerializer.Serialize(new CaptureKey(KeyCaptureTarget.PasteAgain), BridgeJsonContext.Default.CaptureKey);

        Assert.Equal("""{"target":"pasteAgain"}""", json);
    }
}
