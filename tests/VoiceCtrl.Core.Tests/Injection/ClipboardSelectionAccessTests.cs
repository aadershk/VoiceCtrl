using VoiceCtrl.Core.Injection;
using VoiceCtrl.Core.Rewrite;

namespace VoiceCtrl.Core.Tests.Injection;

/// <summary>The rules for reading a selection through the clipboard and the keyboard, against a
/// scripted Windows: what the focused app does with Ctrl+C and the arrow keys.</summary>
public class ClipboardSelectionAccessTests
{
    private sealed class FakeOs : ISelectionOs
    {
        public bool Elevated { get; set; }

        public bool ModifiersRelease { get; set; } = true;

        /// <summary>What the app copies on Ctrl+C; null copies nothing, as an app with no selection does.</summary>
        public Func<string?> OnCopy { get; set; } = () => null;

        public FakeOs() => OnCopy = () => Box?.Selected;

        public string? Clipboard { get; set; } = "what the user had";

        /// <summary>How many sequence checks pass before Ctrl+C's copy lands, as in a slow app.</summary>
        public int CopyLandsAfterChecks { get; set; }

        public List<string> Log { get; } = [];

        /// <summary>Clipboard reads made while a copy was on its way: on Windows each one stalled
        /// the copying app and this one for about a second.</summary>
        public int ReadsBeforeTheCopyLanded { get; private set; }

        public int Reads { get; private set; }

        private uint _sequence;
        private string? _copyOnItsWay;
        private int _checksLeft;

        public bool IsTargetElevated() => Elevated;

        public Task<bool> WaitForModifiersReleasedAsync(CancellationToken cancellationToken) => Task.FromResult(ModifiersRelease);

        public object? SaveClipboard() => Clipboard;

        public Task RestoreClipboardAsync(object? saved)
        {
            Clipboard = (string?)saved;
            _sequence++;
            Log.Add("restore");
            return Task.CompletedTask;
        }

        public string? ReadClipboardText()
        {
            Reads++;
            ReadsBeforeTheCopyLanded += _copyOnItsWay is null ? 0 : 1;
            return Clipboard;
        }

        public uint ClipboardSequence()
        {
            if (_copyOnItsWay is not null && _checksLeft-- <= 0)
            {
                Land();
            }

            return _sequence;
        }

        public void SendCopy()
        {
            Log.Add("copy");
            if (OnCopy() is { } copied)
            {
                _copyOnItsWay = copied;
                _checksLeft = CopyLandsAfterChecks;
                if (_checksLeft == 0)
                {
                    Land();
                }
            }
        }

        private void Land()
        {
            Clipboard = _copyOnItsWay;
            _copyOnItsWay = null;
            _sequence++;
        }

        public void SendSelectLeft(int count)
        {
            Log.Add($"left:{count}");
            Box?.Move(-count);
        }

        public void SendSelectWordLeft(int count)
        {
            Log.Add($"wordLeft:{count}");
            Box?.WordsLeft(count);
        }

        public void SendSelectRight(int count)
        {
            Log.Add($"right:{count}");
            Box?.Move(count);
        }

        public void SendCollapseToRight()
        {
            Log.Add("collapse");
            Box?.Collapse();
        }

        public void SendBackspace(int count) => Log.Add($"backspace:{count}");

        /// <summary>A text box the keys act on; copying then copies its selection.</summary>
        public TextBox? Box { get; set; }

        public PasteLanded? LastLanding { get; set; }

        public IntPtr Window { get; set; } = 1;

        public IntPtr ForegroundWindow() => Window;

        public bool Terminal { get; set; }

        public bool TerminalSelection { get; set; }

        public bool IsTerminalInFront() => Terminal;

        public bool TerminalHasSelection() => TerminalSelection;

        /// <summary>What a command line's screen shows before its cursor.</summary>
        public string? Screen { get; set; }

        public string? ReadTerminalBeforeCursor(int length) => Screen;
    }

    /// <summary>A box with the caret at the end of <see cref="Text"/>: Shift + arrows move the
    /// selection's left end, Ctrl + Shift + Left stops at each word's start, and a copy reads the
    /// selection through <see cref="Shows"/> (how the app copies it).</summary>
    internal sealed class TextBox(string text)
    {
        public string Text { get; } = text;

        public int Start { get; private set; } = text.Length;

        public Func<string, string> Shows { get; init; } = selected => selected;

        public string? Selected => Start < Text.Length ? Shows(Text[Start..]) : null;

        public void Move(int by) => Start = Math.Clamp(Start + by, 0, Text.Length);

        public void WordsLeft(int count)
        {
            for (int i = 0; i < count; i++)
            {
                int at = Start;
                while (at > 0 && char.IsWhiteSpace(Text[at - 1]))
                {
                    at--;
                }

                while (at > 0 && !char.IsWhiteSpace(Text[at - 1]))
                {
                    at--;
                }

                Start = at;
            }
        }

        public void Collapse() => Start = Text.Length;
    }

    private static ClipboardSelectionAccess Access(FakeOs os) =>
        new(os, copyTimeout: TimeSpan.FromMilliseconds(60), pollInterval: TimeSpan.FromMilliseconds(10));

    /// <summary>4.1 · 47: nothing is written before Ctrl+C. A write makes File Explorer read the
    /// clipboard a few ms later, just as a classic box opens it to copy, and that box then copies
    /// nothing (2 Rewrites in 20).</summary>
    [Fact]
    public async Task Selection_IsReturned_AndTheClipboardPutBack_WithNothingWrittenFirst()
    {
        var os = new FakeOs { OnCopy = () => "the selected words" };

        string? selected = await Access(os).CopySelectionAsync(CancellationToken.None);

        Assert.Equal("the selected words", selected);
        Assert.Equal("what the user had", os.Clipboard);
        Assert.Equal(["copy", "restore"], os.Log);
    }

    [Fact]
    public async Task NothingSelected_IsNull_AndTheClipboardIsNotTouched()
    {
        var os = new FakeOs();

        string? selected = await Access(os).CopySelectionAsync(CancellationToken.None);

        Assert.Null(selected);
        Assert.Equal("what the user had", os.Clipboard);
        Assert.Equal(["copy"], os.Log);
        Assert.Equal(0, os.Reads);
    }

    /// <summary>4.1 · 46: reading while the copy was on its way stalled Rewrite for about a second
    /// (38's 1.67 s), and with a timed wait the selection was then missed.</summary>
    [Fact]
    public async Task ASlowApp_IsReadOnlyOnceItsCopyLands()
    {
        var os = new FakeOs { OnCopy = () => "the selected words", CopyLandsAfterChecks = 3 };

        var access = new ClipboardSelectionAccess(os, copyTimeout: TimeSpan.FromSeconds(2), pollInterval: TimeSpan.FromMilliseconds(1));

        string? selected = await access.CopySelectionAsync(CancellationToken.None);

        Assert.Equal("the selected words", selected);
        Assert.Equal(0, os.ReadsBeforeTheCopyLanded);
        Assert.Equal(1, os.Reads);
    }

    /// <summary>4.1 · 46: counted polls made 38's 500 ms wait 0.85 s; a 1 ms poll counted makes it
    /// about 1.5 s on Windows' default timer.</summary>
    [Fact]
    public async Task NothingSelected_WaitsTheCopyTimeout_NotMore()
    {
        var access = new ClipboardSelectionAccess(new FakeOs(), copyTimeout: TimeSpan.FromMilliseconds(100), pollInterval: TimeSpan.FromMilliseconds(1));
        var clock = System.Diagnostics.Stopwatch.StartNew();

        Assert.Null(await access.CopySelectionAsync(CancellationToken.None));
        Assert.InRange(clock.ElapsedMilliseconds, 100, 400);
    }

    /// <summary>An app that empties the clipboard on Ctrl+C still changed it: the user's is put back.</summary>
    [Fact]
    public async Task AnEmptyCopy_IsNothingSelected_AndTheClipboardPutBack()
    {
        var os = new FakeOs { OnCopy = () => "" };

        Assert.Null(await Access(os).CopySelectionAsync(CancellationToken.None));
        Assert.Equal("what the user had", os.Clipboard);
    }

    [Fact]
    public async Task ElevatedTarget_IsNotTouched()
    {
        var os = new FakeOs { Elevated = true, OnCopy = () => "text" };

        Assert.Null(await Access(os).CopySelectionAsync(CancellationToken.None));
        Assert.Empty(os.Log);
    }

    [Fact]
    public async Task KeysStillHeld_NothingIsSent()
    {
        var os = new FakeOs { ModifiersRelease = false, OnCopy = () => "text" };

        Assert.Null(await Access(os).CopySelectionAsync(CancellationToken.None));
        Assert.DoesNotContain("copy", os.Log);
    }

    [Fact]
    public async Task SelectPreceding_WalksBackOneStepPerCharacter_AndConfirmsWhatItSelected()
    {
        var os = new FakeOs { OnCopy = () => "Hello there." };

        PrecedingText selected = await Access(os).SelectPrecedingAsync("Hello there.", CancellationToken.None);

        Assert.Equal(PrecedingText.Selected, selected);
        Assert.Equal(["left:12", "copy", "restore"], os.Log);
    }

    [Fact]
    public async Task SelectPreceding_CountsAnEmojiAndALineBreakAsOneStepEach()
    {
        var os = new FakeOs { OnCopy = () => "a😀\r\nb" };

        await Access(os).SelectPrecedingAsync("a😀\r\nb", CancellationToken.None);

        Assert.Contains("left:4", os.Log);
    }

    [Fact]
    public async Task SelectPreceding_IgnoresLineEndingAndSpacingDifferences()
    {
        var os = new FakeOs { OnCopy = () => "line one\nline  two " };

        Assert.Equal(PrecedingText.Selected, await Access(os).SelectPrecedingAsync("line one\r\nline two", CancellationToken.None));
    }

    [Fact]
    public async Task SelectPreceding_WhenTheTextIsNotThere_PutsTheCaretBack()
    {
        var os = new FakeOs { OnCopy = () => "something else entirely" };

        PrecedingText selected = await Access(os).SelectPrecedingAsync("Hello there.", CancellationToken.None);

        Assert.Equal(PrecedingText.NotThere, selected);
        Assert.Equal("collapse", os.Log[^1]);
    }

    [Fact]
    public async Task SelectPreceding_WhenNothingCopies_PutsTheCaretBack()
    {
        var os = new FakeOs();

        Assert.Equal(PrecedingText.NotThere, await Access(os).SelectPrecedingAsync("Hello there.", CancellationToken.None));
        Assert.Equal("collapse", os.Log[^1]);
    }

    [Theory]
    [InlineData("")]
    public async Task SelectPreceding_NothingToSelect_SendsNothing(string text)
    {
        var os = new FakeOs();

        Assert.Equal(PrecedingText.NotThere, await Access(os).SelectPrecedingAsync(text, CancellationToken.None));
        Assert.Empty(os.Log);
    }

    [Fact]
    public async Task SelectPreceding_AHugeText_IsRefusedWithoutSendingKeys()
    {
        var os = new FakeOs { OnCopy = () => "x" };

        Assert.Equal(PrecedingText.NotThere, await Access(os).SelectPrecedingAsync(new string('x', 4001), CancellationToken.None));
        Assert.Empty(os.Log);
    }

    // ---- 4.1 · 84: the last Dictation, found the way it landed ------------------------------

    private static readonly string LongDictation = string.Join(' ', Enumerable.Repeat("This sentence makes a long Dictation.", 6));

    /// <summary>A one-minute Dictation walked by characters took Chromium apps 4–5 s, past the copy's wait.</summary>
    [Fact]
    public async Task ALongDictation_IsWalkedByWordsFirst_ThenByCharacters()
    {
        var os = new FakeOs { Box = new TextBox("Earlier text. " + LongDictation) };

        Assert.Equal(PrecedingText.Selected, await Access(os).SelectPrecedingAsync(LongDictation, CancellationToken.None));
        Assert.Equal(LongDictation, os.Box.Selected);
        Assert.Equal("wordLeft:33", os.Log[0]);
        Assert.Equal(1, os.Log.Count(entry => entry.StartsWith("left:", StringComparison.Ordinal)));
    }

    /// <summary>Gmail and Docs turn "- milk" into a real bullet, so walking the markers went too far.</summary>
    [Fact]
    public async Task AWalkThatWentTooFar_GivesBackTheExtraAtTheLeft()
    {
        const string text = "Shopping:\n- milk\n- eggs";
        var os = new FakeOs { Box = new TextBox("Intro line.\nShopping:\nmilk\neggs") };

        Assert.Equal(PrecedingText.Selected, await Access(os).SelectPrecedingAsync(text, CancellationToken.None));
        Assert.Equal("Shopping:\nmilk\neggs", os.Box.Selected);
        Assert.Contains("right:4", os.Log);
    }

    [Fact]
    public async Task WhatLanded_IsSelected_WithTheJoinsSpaceAfterIt()
    {
        var os = new FakeOs
        {
            Box = new TextBox("Before inserted words "),
            LastLanding = new PasteLanded("inserted words", "inserted words ", 1, Terminal: false),
        };

        Assert.Equal(PrecedingText.Selected, await Access(os).SelectPrecedingAsync("inserted words", CancellationToken.None));
        Assert.Equal("left:15", os.Log[0]);
    }

    [Fact]
    public async Task PastedIntoAnotherWindow_SendsNothing()
    {
        var os = new FakeOs { Box = new TextBox("Hello."), LastLanding = new PasteLanded("Hello.", "Hello.", 2, Terminal: false) };

        Assert.Equal(PrecedingText.NotThere, await Access(os).SelectPrecedingAsync("Hello.", CancellationToken.None));
        Assert.Empty(os.Log);
    }

    [Fact]
    public async Task StillSelected_IsCheckedByCopyingAgain()
    {
        var os = new FakeOs { Box = new TextBox("Hello there.") };
        var access = Access(os);
        await access.SelectPrecedingAsync("Hello there.", CancellationToken.None);

        Assert.True(await access.IsStillSelectedAsync(CancellationToken.None));
        os.Box.Collapse(); // the user clicked elsewhere meanwhile
        Assert.False(await access.IsStillSelectedAsync(CancellationToken.None));
    }

    [Fact]
    public async Task Unselect_PutsTheCaretBack_OnlyInTheSameWindow()
    {
        var os = new FakeOs { Box = new TextBox("Hello there.") };
        var access = Access(os);
        await access.SelectPrecedingAsync("Hello there.", CancellationToken.None);
        os.Window = 2;

        await access.UnselectAsync();

        Assert.DoesNotContain("collapse", os.Log);
        Assert.Equal("Hello there.", os.Box.Selected);
    }

    [Fact]
    public async Task Unselect_AfterASelection_CollapsesIt()
    {
        var os = new FakeOs { Box = new TextBox("Hello there.") };
        var access = Access(os);
        await access.SelectPrecedingAsync("Hello there.", CancellationToken.None);

        await access.UnselectAsync();

        Assert.Null(os.Box.Selected);
    }

    /// <summary>Ctrl+C in a command line with nothing selected stops the program or clears the line.</summary>
    [Fact]
    public async Task ACommandLine_IsNotSentCtrlC_WithoutItsOwnSelection()
    {
        var os = new FakeOs { Terminal = true, OnCopy = () => "text" };

        Assert.Null(await Access(os).CopySelectionAsync(CancellationToken.None));
        Assert.Empty(os.Log);

        os.TerminalSelection = true;
        Assert.Equal("text", await Access(os).CopySelectionAsync(CancellationToken.None));
    }

    [Fact]
    public async Task ACommandLine_FindsTheDictationOnScreen_AndErasesItOnlyRightBeforeThePaste()
    {
        var os = new FakeOs
        {
            LastLanding = new PasteLanded("fix the build\nthen test", "fix the build\nthen test", 1, Terminal: true),
            Screen = "│ > fix the build    │\n│   then test        │",
        };
        var access = Access(os);

        Assert.Equal(PrecedingText.InTerminal, await access.SelectPrecedingAsync("fix the build\nthen test", CancellationToken.None));
        Assert.Empty(os.Log);

        Assert.True(await access.EraseInTerminalAsync(CancellationToken.None));
        Assert.Equal(["backspace:23"], os.Log);
    }

    [Fact]
    public async Task ACommandLine_ThatNoLongerShowsIt_IsNotErased()
    {
        var os = new FakeOs { LastLanding = new PasteLanded("fix it", "fix it", 1, Terminal: true), Screen = "> fix it" };
        var access = Access(os);
        await access.SelectPrecedingAsync("fix it", CancellationToken.None);
        os.Screen = "> fix it and more";

        Assert.False(await access.EraseInTerminalAsync(CancellationToken.None));
        Assert.Empty(os.Log);
    }

    [Theory]
    [InlineData("- milk\r\n- eggs", "milk eggs")]
    [InlineData("1.\tOpen\n2.\tSave", "Open Save")]
    [InlineData("a\uFFFC b ", "a b")]
    public void Normalize_IgnoresListMarkersSpacingAndObjects(string text, string normalized) =>
        Assert.Equal(normalized, ClipboardSelectionAccess.Normalize(text));
}
