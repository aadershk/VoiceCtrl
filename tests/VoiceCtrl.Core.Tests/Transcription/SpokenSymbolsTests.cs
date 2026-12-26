using VoiceCtrl.Core.Transcription;

namespace VoiceCtrl.Core.Tests.Transcription;

/// <summary>Spoken symbols (ticket 31): the careful rules, the command finish, the gate and the guard.
/// Most inputs are what Parakeet really wrote for ticket 30's recordings.</summary>
public sealed class SpokenSymbolsTests
{
    // 4.1 · 63: the owner's test said these; the speech model wrote the words.
    [Theory]
    [InlineData("Npm install dash dash save dev typescript.", "Npm install --save-dev typescript.")]
    [InlineData("npm install dash dash save dash dev typescript", "npm install --save-dev typescript")]
    [InlineData("Git push dash dash force with lease.", "Git push --force-with-lease.")]
    [InlineData("Pip install dash dash no cache dir pandas.", "Pip install --no-cache-dir pandas.")]
    [InlineData("The meeting link is zoom.us slash j slash eight four one two nine zero.", "The meeting link is zoom.us/j/841290.")]
    [InlineData("The meeting link is zoom.us/j/8 4 1 2 2 9 0.", "The meeting link is zoom.us/j/8412290.")]
    [InlineData("Open src slash app slash eight.", "Open src/app/eight.")]
    public void Apply_JoinsFlagsAndALinksDigits(string heard, string expected) =>
        Assert.Equal(expected, SpokenSymbolRules.Apply(heard));

    // 4.1 · 69: Flash-Lite wrote ".com" for "the dot com team"; a dotfile and an address stay.
    [Theory]
    [InlineData("Send it to the .com team.", "Send it to the dot com team.")]
    [InlineData("Open the .env file.", "Open the .env file.")]
    [InlineData("Open config.json and email john@example.com.", "Open config.json and email john@example.com.")]
    public void ADotComAfterADeterminer_IsTheWords(string text, string expected) =>
        Assert.Equal(expected, SpokenSymbolRules.DotAfterDeterminerAsWord(text));

    // 4.1 · 69: Flash-Lite's symbols against the rules'.
    [Theory]
    [InlineData("print(\"Hello, World!\")", "print \"hello world\"", true)]
    [InlineData("First item\nSecond item", "- first item\n- second item", true)]
    [InlineData("The path is /main.py", "The path is app/main.py", false)]
    [InlineData("Send it to the dot com team.", "Send it to the dot com team", false)]
    public void SymbolsDiffer_ComparesCodeQuotesBracketsAndBullets(string first, string second, bool differ) =>
        Assert.Equal(differ, SpokenSymbolRules.SymbolsDiffer(first, second));

    [Theory]
    [InlineData("Cd documents/project.", "cd documents/project")]
    [InlineData("Git checkout -b feature/login.", "git checkout -b feature/login")]
    [InlineData("Npm install --save-dev type script", "npm install --save-dev typescript")]
    [InlineData("Python main.py --help.", "python main.py --help")]
    [InlineData("Git status.", "git status")]
    [InlineData("Git check out main.", "git checkout main")]
    [InlineData("Git keeps failing on main.py, can you check?", "Git keeps failing on main.py, can you check?")]
    [InlineData("Python is slow when I run main.py.", "Python is slow when I run main.py")]
    [InlineData("Git should never rewrite the history of the main branch.", "Git should never rewrite the history of the main branch")]
    [InlineData("Fix the type script errors in app/main.ts.", "Fix the type script errors in app/main.ts")]
    public void FinishCommands_TypesATerminalCommandAsTyped(string text, string expected) =>
        Assert.Equal(expected, SpokenSymbolRules.FinishCommands(text, terminal: true, spokenSymbols: true));

    [Fact]
    public void FinishCommands_LeavesACommandOutsideATerminalAlone() =>
        Assert.Equal("Git checkout -b feature/login.", SpokenSymbolRules.FinishCommands("Git checkout -b feature/login.", terminal: false, spokenSymbols: true));

    [Theory]
    [InlineData("Slash research.", "/research.")]
    [InlineData("Slash research how other dictation tools handle punctuation.", "/research how other dictation tools handle punctuation.")]
    [InlineData("Forward slash compact.", "/compact.")]
    [InlineData("Check index.ts for errors.", "Check index.ts for errors.")]
    [InlineData("Run git push dash dash force.", "Run git push --force.")]
    [InlineData("Run npm install dash g typescript.", "Run npm install -g typescript.")]
    [InlineData("Rename it to snake underscore case.", "Rename it to snake_case.")]
    [InlineData("Set the variable to max underscore retries.", "Set the variable to max_retries.")]
    [InlineData("The path is app slash main.py.", "The path is app/main.py.")]
    [InlineData("The path is app slash main dot py.", "The path is app/main.py.")]
    [InlineData("Go to tilde slash projects.", "Go to ~/projects.")]
    [InlineData("Print open quote hello world close quote.", "Print \"hello world\".")]
    [InlineData("Send it to john at sign example.com.", "Send it to john@example.com.")]
    [InlineData("Send it to john at example dot com.", "Send it to john@example.com.")]
    [InlineData("Post it in hash sign general.", "Post it in #general.")]
    [InlineData("Are you coming tonight question mark?", "Are you coming tonight?")]
    [InlineData("Are you coming tonight? Question mark.", "Are you coming tonight?")]
    [InlineData("The meeting is at 3 comma then lunch.", "The meeting is at 3, then lunch.")]
    [InlineData("First point colon the budget is late period.", "First point: the budget is late.")]
    [InlineData("Open the file config dot json.", "Open the file config.json.")]
    [InlineData("Add the dot env file to gitignore.", "Add the .env file to gitignore.")]
    [InlineData("Dash first item\nDash second item.", "- First item\n- Second item.")]
    public void Rules_TurnASymbolMeantIntoItsCharacter(string heard, string expected) =>
        Assert.Equal(expected, SpokenSymbolRules.Apply(heard));

    [Theory]
    [InlineData("The comma is missing here.")]
    [InlineData("I took the slash route home.")]
    [InlineData("Send it to the dot com team.")]
    [InlineData("We need at least two people.")]
    [InlineData("Look at the file before you change it.")]
    [InlineData("Add a short dash of humor to the intro.")]
    [InlineData("They want to slash the budget by half.")]
    [InlineData("Over a period of three weeks the numbers improved.")]
    [InlineData("Explain what the slash command does in Claude Code.")]
    [InlineData("Why does the dot product need two vectors?")]
    [InlineData("Underscore the main point in the summary.")]
    [InlineData("Put a dash between the two dates.")]
    [InlineData("The question mark at the end looks wrong.")]
    [InlineData("At the start of the meeting we went through the numbers.")]
    [InlineData("Let's hash out the details tomorrow.")]
    [InlineData("The colon in the title should go.")]
    [InlineData("Tag at Sarah in the thread.")]
    [InlineData("Why is the period after the name missing?")]
    [InlineData("Put a question mark at the end of the title.")]
    public void Rules_KeepAWordTalkedAbout(string heard) =>
        Assert.Equal(heard, SpokenSymbolRules.Apply(heard));

    [Fact]
    public void Literal_KeepsTheWordAndDropsItself() =>
        Assert.Equal("Type slash between the dates.", SpokenSymbolRules.Apply("Type literal slash between the dates."));

    [Fact]
    public void Literal_AtTheStartLeavesACapital() =>
        Assert.Equal("Comma is a nice word.", SpokenSymbolRules.Apply("Literal comma is a nice word."));

    [Fact]
    public void Slash_NamingAKnownCommandJoinsItsWordsWithHyphens() =>
        Assert.Equal("/code-review the last commit.", SpokenSymbolRules.Apply("Slash code review the last commit."));

    [Fact]
    public void Slash_InAPathStaysAPathEvenThroughACommandName() =>
        Assert.Equal("Open src/config/app.ts.", SpokenSymbolRules.Apply("Open src slash config slash app dot ts."));

    [Fact]
    public void Lines_AreJudgedOneByOne() =>
        Assert.Equal("Hello.\n/clear", SpokenSymbolRules.Apply("Hello.\nSlash clear"));

    [Theory]
    [InlineData("/research.", false, "/research")]
    [InlineData("/Research how it works.", false, "/research how it works")]
    [InlineData("/code review the diff.", false, "/code-review the diff")]
    [InlineData("/research: how other dictation tools handle punctuation", true, "/research how other dictation tools handle punctuation")]
    [InlineData("Run the tests and show me what failed.", true, "Run the tests and show me what failed")]
    [InlineData("Run the tests and show me what failed.", false, "Run the tests and show me what failed.")]
    [InlineData("Wait for it...", true, "Wait for it...")]
    [InlineData("/research the layout\nThen the colours.", false, "/research the layout\nThen the colours.")]
    [InlineData("/research the file app/main.py.", false, "/research the file app/main.py")]
    public void FinishCommands_TypesACommandAndATerminalLineAsTyped(string text, bool terminal, string expected) =>
        Assert.Equal(expected, SpokenSymbolRules.FinishCommands(text, terminal, spokenSymbols: true));

    [Fact]
    public void FinishCommands_DropsALiteralTheModelLeftIn() =>
        Assert.Equal("Type slash here.", SpokenSymbolRules.FinishCommands("Type literal slash here.", false, spokenSymbols: true));

    [Fact]
    public void FinishCommands_GivesBackTheWordALiteralAskedFor() =>
        Assert.Equal("Type slash between the dates", SpokenSymbolRules.FinishCommands("Type literal /between the dates", false, spokenSymbols: true));

    [Theory]
    [InlineData("/clear")]
    [InlineData("The comma is missing.")]
    public void Gate_KeepsAShortSymbolDictationInstant(string text) =>
        Assert.False(SmartCleanupGate.ShouldRun(text, Context(spokenSymbols: true)));

    [Theory]
    [InlineData("I took the slash route home.", "I took the /root home.", true)]
    [InlineData("Explain what the slash command does.", "Explain what the /include code command does.", true)]
    [InlineData("Send it to the dot com team.", "Send it to the .com team", true)]
    [InlineData("Slash research how it works.", "/research how it works", false)]
    [InlineData("The comma is missing.", "The comma is missing.", false)]
    [InlineData("Open the file config dot json.", "Open the file config.json.", false)]
    public void Veto_CatchesANameTalkedAboutTurnedIntoCode(string said, string written, bool dropped) =>
        Assert.Equal(dropped, SpokenSymbolRules.DroppedNameTalkedAbout(said, written));

    [Theory]
    [InlineData("Slash research.", "/research")]
    [InlineData("Run git push dash dash force.", "Run git push --force.")]
    [InlineData("The path is app slash main.py.", "The path is app/main.py.")]
    [InlineData("Rename it to snake underscore case.", "Rename it to snake_case.")]
    [InlineData("Type literal slash between the dates.", "Type slash between the dates.")]
    public void Guard_AcceptsANameGivingWayToItsCharacter(string heard, string output)
    {
        Assert.True(SmartCleanupGuard.Check(heard, output, CleanupLevels.Standard, Array.Empty<string>()).Accepted);
        Assert.True(SmartCleanupGuard.Check(heard, output, CleanupLevels.Verbatim, Array.Empty<string>()).Accepted);
    }

    [Theory]
    [InlineData("Explain what the slash command does.", "Explain what the /command does.")]
    [InlineData("Send it to the dot com team.", "Send it to the .com team.")]
    [InlineData("Explain what the command does in code.", "Explain what the `/include` does in code.")]
    [InlineData("Tag Sarah in the thread.", "Tag @Sarah in the thread.")]
    public void Guard_RefusesASymbolNobodyMeant(string heard, string output) =>
        Assert.False(SmartCleanupGuard.Check(heard, output, CleanupLevels.Standard, Array.Empty<string>()).Accepted);

    [Fact]
    public void Prompts_CarryTheRuleOnlyWhenTheSettingIsOn()
    {
        Assert.Contains("Spoken symbols", GeminiPrompt.Build(Context(spokenSymbols: true), string.Empty, []));
        Assert.DoesNotContain("Spoken symbols", GeminiPrompt.Build(Context(spokenSymbols: false), string.Empty, []));
        Assert.Contains("said on purpose", SmartCleanupPrompt.System(CleanupLevels.Standard, string.Empty, spokenSymbols: true));
        Assert.DoesNotContain("said on purpose", SmartCleanupPrompt.System(CleanupLevels.Standard, string.Empty));
        Assert.Contains("Spoken symbols", TranscriptCleanupPrompt.System(Context(spokenSymbols: true), string.Empty, []));
    }

    [Fact]
    public void Context_KnowsATerminal()
    {
        PromptDefaults defaults = new(CleanupLevels.Standard, true, [], []);
        Assert.True(GeminiPrompt.ContextFor(null, "WindowsTerminal", defaults).Terminal);
        Assert.False(GeminiPrompt.ContextFor(null, "slack", defaults).Terminal);
        Assert.True(GeminiPrompt.ContextFor(null, "slack", defaults).SpokenSymbols);
    }

    private static PromptContext Context(bool spokenSymbols) =>
        new(CleanupLevels.Standard, null, null, null, false, SpokenSymbols: spokenSymbols);
}
