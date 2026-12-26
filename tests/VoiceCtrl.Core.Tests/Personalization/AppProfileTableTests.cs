using VoiceCtrl.Core.Personalization;
using Xunit;

namespace VoiceCtrl.Core.Tests.Personalization;

public class AppProfileTableTests
{
    /// <summary>The profiles.json 4.0 seeded, Slack and VS Code entries included: files like it must
    /// keep loading after 4.1 · 45 stopped seeding the entries.</summary>
    internal const string FourOhStarterFile = """
        {
          "_comment": [
            "Per-app dictation overrides, keyed by process name (with or without .exe).",
            "Every field is optional. Omit one to keep VoiceCtrl's built-in behaviour for it.",
            "tone:         free text, or \"none\" to suppress the built-in tone hint",
            "formatting:   \"structured\" (Markdown lists), \"prose\" (chat lines), \"paragraphs\", or \"none\"",
            "app:          the app's name as the Hub shows it",
            "cleanup:      \"verbatim\" (word for word), \"light\", \"standard\" or \"aggressive\"",
            "emailLayout:  true to lay the text out as an email, false never to (email apps are on by default)",
            "instructions: anything else to tell the model when dictating into this app",
            "The two entries below match the built-in defaults. Edit or delete them freely."
          ],

          "slack": {
            "app": "Slack",
            "tone": "casual, conversational tone; contractions are fine",
            "formatting": "prose"
          },

          "code": {
            "app": "Visual Studio Code",
            "tone": "likely a code comment or commit message; preserve technical terms and casing exactly as spoken",
            "formatting": "structured"
          }
        }
        """;

    [Fact]
    public void ReadsEveryField()
    {
        AppProfileTable table = AppProfileTable.Parse("""
            {
              "slack": {
                "tone": "casual",
                "formatting": "prose",
                "cleanup": "light",
                "instructions": "keep it short"
              }
            }
            """);

        AppProfile profile = Assert.IsType<AppProfile>(table.Resolve("slack"));

        Assert.Equal("casual", profile.Tone);
        Assert.Equal("prose", profile.Formatting);
        Assert.Equal("light", profile.Cleanup);
        Assert.Equal("keep it short", profile.Instructions);
    }

    [Theory]
    [InlineData("slack")]
    [InlineData("slack.exe")]
    [InlineData("Slack.EXE")]
    public void ResolvesWithOrWithoutTheExeSuffix(string lookup)
    {
        // Task Manager shows "slack.exe" while the foreground window reports "slack", and the file
        // is written by hand from whichever the user happened to be looking at.
        AppProfileTable table = AppProfileTable.Parse("""{ "slack.exe": { "tone": "casual" } }""");

        Assert.NotNull(table.Resolve(lookup));
    }

    [Fact]
    public void FieldNamesAreCaseInsensitive()
    {
        AppProfileTable table = AppProfileTable.Parse("""{ "slack": { "Tone": "casual" } }""");

        Assert.Equal("casual", table.Resolve("slack")?.Tone);
    }

    [Fact]
    public void OmittedFieldsStayNull_SoTheyCanFallThroughToTheBuiltIns()
    {
        AppProfileTable table = AppProfileTable.Parse("""{ "slack": { "tone": "casual" } }""");
        AppProfile profile = Assert.IsType<AppProfile>(table.Resolve("slack"));

        Assert.Null(profile.Formatting);
        Assert.Null(profile.Cleanup);
        Assert.Null(profile.Instructions);
    }

    [Fact]
    public void UnknownApplication_ResolvesToNull()
    {
        AppProfileTable table = AppProfileTable.Parse("""{ "slack": { "tone": "casual" } }""");

        Assert.Null(table.Resolve("notepad"));
    }

    [Fact]
    public void NullProcessName_ResolvesToNull()
    {
        Assert.Null(AppProfileTable.Parse("""{ "slack": { "tone": "casual" } }""").Resolve(null));
    }

    [Fact]
    public void TheSeedFile_HasNoApps_OnlyItsNotes()
    {
        AppProfileTable table = AppProfileTable.Parse(AppProfileTable.SeedContents);

        Assert.Equal(0, table.Count);
        Assert.Contains(AppProfileTable.ExtractComment(AppProfileTable.SeedContents), line => line.Contains("Style screen"));
    }

    [Fact]
    public void FourOhsStarterFile_StillParsesIntoItsTwoEntries()
    {
        // The comment block at the top of the file is a JSON array, which would abort a straight
        // dictionary deserialization and silently discard the user's real entries.
        AppProfileTable table = AppProfileTable.Parse(FourOhStarterFile);

        Assert.Equal(2, table.Count);
        Assert.Equal("prose", table.Resolve("slack")?.Formatting);
        Assert.Equal("structured", table.Resolve("code")?.Formatting);
    }

    [Fact]
    public void EntryThatIsNotAnObject_IsSkippedWithoutTakingTheRestWithIt()
    {
        AppProfileTable table = AppProfileTable.Parse("""
            { "_comment": ["a note"], "slack": { "tone": "casual" } }
            """);

        Assert.Equal(1, table.Count);
        Assert.NotNull(table.Resolve("slack"));
    }

    [Fact]
    public void MalformedEntry_CostsOnlyThatEntry()
    {
        AppProfileTable table = AppProfileTable.Parse("""
            { "code": { "tone": 5 }, "slack": { "tone": "casual" } }
            """);

        Assert.Null(table.Resolve("code"));
        Assert.NotNull(table.Resolve("slack"));
    }

    [Fact]
    public void CommentsAndTrailingCommasAreTolerated()
    {
        AppProfileTable table = AppProfileTable.Parse("""
            {
              // hand-edited files pick these up from other config formats
              "slack": { "tone": "casual", },
            }
            """);

        Assert.NotNull(table.Resolve("slack"));
    }

    [Fact]
    public void InvalidJson_FallsBackToEmptyRatherThanFailingTheTranscription()
    {
        AppProfileTable table = AppProfileTable.Parse("{ this is not json");

        Assert.Equal(0, table.Count);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void EmptyFile_IsEmpty(string contents)
    {
        Assert.Equal(0, AppProfileTable.Parse(contents).Count);
    }

    [Fact]
    public void Entries_AreAlphabeticalByProcessName_RegardlessOfFileOrder()
    {
        AppProfileTable table = AppProfileTable.Parse("""
            { "slack": { "tone": "casual" }, "code": { "tone": "terse" } }
            """);

        Assert.Equal(["code", "slack"], table.Entries.Select(entry => entry.Key));
    }

    [Fact]
    public void ExtractComment_ReadsTheCommentArray()
    {
        IReadOnlyList<string> comment = AppProfileTable.ExtractComment(AppProfileTable.SeedContents);

        Assert.NotEmpty(comment);
        Assert.Contains(comment, line => line.Contains("Apps set differently"));
    }

    [Fact]
    public void ExtractComment_NoCommentProperty_ReturnsEmpty()
    {
        Assert.Empty(AppProfileTable.ExtractComment("""{ "slack": { "tone": "casual" } }"""));
    }

    [Theory]
    [InlineData("")]
    [InlineData("not json")]
    public void ExtractComment_InvalidJson_ReturnsEmpty(string json)
    {
        Assert.Empty(AppProfileTable.ExtractComment(json));
    }

    [Fact]
    public void Format_RoundTripsThroughParse_PreservingEveryField()
    {
        IReadOnlyList<string> comment = AppProfileTable.ExtractComment(AppProfileTable.SeedContents);
        KeyValuePair<string, AppProfile>[] entries =
        [
            new("code", new AppProfile { Tone = "terse", Formatting = "structured", Cleanup = "aggressive", Instructions = "preserve casing" }),
            new("slack", new AppProfile { Tone = "casual" }),
        ];

        string formatted = AppProfileTable.Format(comment, entries);
        AppProfileTable reparsed = AppProfileTable.Parse(formatted);

        Assert.Equal(comment, AppProfileTable.ExtractComment(formatted));
        Assert.Equal("terse", reparsed.Resolve("code")?.Tone);
        Assert.Equal("structured", reparsed.Resolve("code")?.Formatting);
        Assert.Equal("aggressive", reparsed.Resolve("code")?.Cleanup);
        Assert.Equal("preserve casing", reparsed.Resolve("code")?.Instructions);
        Assert.Equal("casual", reparsed.Resolve("slack")?.Tone);
    }

    [Fact]
    public void Format_UnsetFields_AreOmittedRatherThanWrittenAsNull()
    {
        // A field written as an explicit JSON null would still deserialize back to the same null,
        // but leaving it out entirely is what keeps a hand-edited file's own field ordering intact
        // and matches how CustomDictionary/SnippetTable's Format functions never restate absence.
        string formatted = AppProfileTable.Format([], [new("slack", new AppProfile { Tone = "casual" })]);

        Assert.DoesNotContain("null", formatted);
        Assert.DoesNotContain("formatting", formatted, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Format_NoComment_OmitsTheCommentProperty()
    {
        string formatted = AppProfileTable.Format([], [new("slack", new AppProfile { Tone = "casual" })]);

        Assert.DoesNotContain("_comment", formatted);
    }
}
