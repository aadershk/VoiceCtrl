using System.IO;
using VoiceCtrl.Core.Config;
using VoiceCtrl.Core.Hotkey;
using VoiceCtrl.Core.Rewrite;
using Xunit;

namespace VoiceCtrl.Core.Tests.Rewrite;

/// <summary>4.1 · 19: the Saved rewrites list, its rules, what loading keeps, and saying a name.</summary>
public class SavedRewriteTests
{
    private static readonly PasteAgainKey PasteAgain = new();

    private static SavedRewrite Named(string name, string instruction = "Make it shorter.", PasteAgainKey? key = null) =>
        new() { Name = name, Instruction = instruction, Key = key };

    private static PasteAgainKey Chord(int vk, string label, params string[] modifiers) =>
        new() { Modifiers = modifiers, KeyVk = vk, KeyLabel = label };

    [Fact]
    public void BuiltIns_ArePolishAndAiPrompt_OnWinAltPAndWinAltA()
    {
        Assert.Equal(["Polish", "AI prompt"], SavedRewrite.BuiltIns.Select(r => r.Name));
        Assert.Equal(["Win", "Alt", "P"], SavedRewrite.Polish.Key!.Chips);
        Assert.Equal(["Win", "Alt", "A"], SavedRewrite.AiPrompt.Key!.Chips);
        Assert.All(SavedRewrite.BuiltIns, r => Assert.Equal(SavedRewriteEditError.None, SavedRewriteList.Check(r.Name, r.Instruction)));
    }

    [Fact]
    public void Settings_NeverChanged_UseTheBuiltIns()
    {
        var section = new DictationSection();

        Assert.Null(section.SavedRewrites);
        Assert.Equal(["Polish", "AI prompt"], section.SavedRewritesInUse.Select(r => r.Name));
    }

    [Fact]
    public void Settings_AnEmptyList_IsTheUsersChoice()
    {
        var section = new DictationSection { SavedRewrites = [] };

        Assert.Empty(section.SavedRewritesInUse);
    }

    [Fact]
    public void Settings_ABuiltInKeyThatIsPasteAgains_IsLeftOff()
    {
        var section = new DictationSection { PasteAgain = SavedRewrite.Polish.Key! };

        Assert.Null(section.SavedRewritesInUse[0].Key);
        Assert.NotNull(section.SavedRewritesInUse[1].Key);
    }

    [Fact]
    public void Loading_DropsUnusableEntries_KeepsTheFirstOfAName_AndAtMostTen()
    {
        List<SavedRewrite?> stored =
        [
            Named(" Polish "),
            null,
            Named(""),
            Named(new string('x', 31)),
            Named("Empty", "   "),
            Named("Too long", string.Join(' ', Enumerable.Repeat("word", 61))),
            Named("polish", "A second one."),
            .. Enumerable.Range(1, 12).Select(i => Named($"Rewrite {i}")),
        ];

        IReadOnlyList<SavedRewrite> kept = SavedRewriteList.Sanitize(stored, PasteAgain);

        Assert.Equal(10, kept.Count);
        Assert.Equal("Polish", kept[0].Name);
        Assert.Equal("Rewrite 9", kept[^1].Name);
    }

    [Fact]
    public void Loading_DropsAKeyThatClashes_ButKeepsTheRewrite()
    {
        PasteAgainKey winAltP = Chord(0x50, "P", "Win", "Alt");
        IReadOnlyList<SavedRewrite> kept = SavedRewriteList.Sanitize(
            [Named("One", key: winAltP), Named("Two", key: winAltP), Named("Three", key: new PasteAgainKey()), Named("Four", key: Chord(0x56, "V", "Ctrl"))],
            PasteAgain);

        Assert.Equal(["One", "Two", "Three", "Four"], kept.Select(r => r.Name));
        Assert.NotNull(kept[0].Key);
        Assert.All(kept.Skip(1), r => Assert.Null(r.Key));
    }

    [Fact]
    public void Store_SanitisesAHandEditedList_AndKeepsNullAsTheBuiltIns()
    {
        string folder = Path.Combine(Path.GetTempPath(), "vc-saved-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            string file = Path.Combine(folder, "settings.json");
            File.WriteAllText(file, """
                { "dictation": { "savedRewrites": [ { "name": "Shorter", "instruction": "Make it shorter." }, { "name": "" }, { "instruction": "No name." } ] } }
                """);
            SettingsStore loaded = SettingsStore.Open(file, () => new UserSettings());

            Assert.Equal(["Shorter"], loaded.Current.Dictation.SavedRewritesInUse.Select(r => r.Name));
            Assert.Null(loaded.Current.Dictation.SavedRewritesInUse[0].Key);

            File.WriteAllText(file, "{}");
            Assert.Null(SettingsStore.Open(file, () => new UserSettings()).Current.Dictation.SavedRewrites);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Theory]
    [InlineData("", SavedRewriteEditError.NameMissing)]
    [InlineData("This name is far too long to fit", SavedRewriteEditError.NameTooLong)]
    public void Save_RefusesABadName(string name, SavedRewriteEditError expected)
    {
        Assert.Equal(expected, SavedRewriteList.Save(SavedRewrite.BuiltIns, null, Named(name), PasteAgain, out _));
    }

    [Fact]
    public void Save_RefusesAnEmptyOrTooLongInstruction()
    {
        Assert.Equal(SavedRewriteEditError.InstructionMissing, SavedRewriteList.Save([], null, Named("X", " "), PasteAgain, out _));
        string sixtyOne = string.Join(' ', Enumerable.Repeat("word", 61));
        Assert.Equal(SavedRewriteEditError.InstructionTooLong, SavedRewriteList.Save([], null, Named("X", sixtyOne), PasteAgain, out _));
    }

    [Fact]
    public void Save_RefusesANameTakenIgnoringCase_ButAnEditMayKeepItsOwn()
    {
        Assert.Equal(SavedRewriteEditError.NameTaken, SavedRewriteList.Save(SavedRewrite.BuiltIns, null, Named("POLISH"), PasteAgain, out _));
        Assert.Equal(SavedRewriteEditError.None, SavedRewriteList.Save(SavedRewrite.BuiltIns, 0, Named("polish"), PasteAgain, out var updated));
        Assert.Equal("polish", updated[0].Name);
    }

    [Fact]
    public void Save_RefusesAKeyThatIsPasteAgainsOrAnothers()
    {
        Assert.Equal(SavedRewriteEditError.KeyInUse,
            SavedRewriteList.Save(SavedRewrite.BuiltIns, null, Named("New", key: SavedRewrite.Polish.Key), PasteAgain, out _));
        Assert.Equal(SavedRewriteEditError.KeyInUse,
            SavedRewriteList.Save(SavedRewrite.BuiltIns, null, Named("New", key: new PasteAgainKey()), PasteAgain, out _));
        Assert.Equal(SavedRewriteEditError.None,
            SavedRewriteList.Save(SavedRewrite.BuiltIns, 0, Named("Polish", key: SavedRewrite.Polish.Key), PasteAgain, out _));
    }

    [Fact]
    public void Save_AddsAtTheEnd_UpToTen()
    {
        IReadOnlyList<SavedRewrite> list = [];
        for (int i = 0; i < SavedRewrite.MaxCount; i++)
        {
            Assert.Equal(SavedRewriteEditError.None, SavedRewriteList.Save(list, null, Named($"R{i}"), PasteAgain, out list));
        }

        Assert.Equal("R9", list[^1].Name);
        Assert.Equal(SavedRewriteEditError.Full, SavedRewriteList.Save(list, null, Named("R10"), PasteAgain, out _));
    }

    [Fact]
    public void RemoveThenRestore_PutsItBackWhereItWas_WithItsKey()
    {
        SavedRewrite? removed = SavedRewriteList.Remove(SavedRewrite.BuiltIns, 0, out IReadOnlyList<SavedRewrite> without);

        Assert.Equal(["AI prompt"], without.Select(r => r.Name));
        Assert.Equal(SavedRewriteEditError.None, SavedRewriteList.Restore(without, 0, removed!, PasteAgain, out IReadOnlyList<SavedRewrite> back));
        Assert.Equal(["Polish", "AI prompt"], back.Select(r => r.Name));
        Assert.NotNull(back[0].Key);
    }

    [Fact]
    public void Restore_AKeyTakenMeanwhile_ComesBackWithoutIt()
    {
        SavedRewrite? removed = SavedRewriteList.Remove(SavedRewrite.BuiltIns, 0, out IReadOnlyList<SavedRewrite> without);
        SavedRewriteList.Save(without, null, Named("Other", key: SavedRewrite.Polish.Key), PasteAgain, out IReadOnlyList<SavedRewrite> taken);

        SavedRewriteList.Restore(taken, 0, removed!, PasteAgain, out IReadOnlyList<SavedRewrite> back);

        Assert.Equal("Polish", back[0].Name);
        Assert.Null(back[0].Key);
    }

    [Theory]
    [InlineData("Polish", "Polish")]
    [InlineData("polish.", "Polish")]
    [InlineData("Polish this, please.", "Polish")]
    [InlineData("Run polish on this", "Polish")]
    [InlineData("Use the AI prompt", "AI prompt")]
    [InlineData("A.I. prompt", "AI prompt")]
    [InlineData("ai prompt it", "AI prompt")]
    public void SayingAName_MatchesThatRewrite(string heard, string expected)
    {
        Assert.Equal(expected, SavedRewriteNames.Match(heard, SavedRewrite.BuiltIns)?.Name);
    }

    [Theory]
    [InlineData("Polish the second paragraph")]
    [InlineData("make it shorter")]
    [InlineData("")]
    [InlineData("polished")]
    public void AnythingMoreThanAName_StaysAnInstructionOfItsOwn(string heard)
    {
        Assert.Null(SavedRewriteNames.Match(heard, SavedRewrite.BuiltIns));
        Assert.Equal(heard, SavedRewriteNames.Resolve(heard, SavedRewrite.BuiltIns));
    }

    [Fact]
    public void Resolve_SwapsANameForItsInstruction()
    {
        Assert.Equal(SavedRewrite.Polish.Instruction, SavedRewriteNames.Resolve("Polish, please.", SavedRewrite.BuiltIns));
    }
}
