using VoiceCtrl.Core.Transcription;

namespace VoiceCtrl.Core.Tests.Transcription;

/// <summary>Where the server's read rules are kept on disk (4.1 · 65).</summary>
public class LlamaServerModelTests
{
    private static ModelRequest Request(string system, string transcript = "hello") => new(system, [("so um yes", "So, yes.")], transcript, 1);

    [Fact]
    public void CleanupRules_AreKeptPerApp_NamedByWhatComesBeforeTheTranscript()
    {
        string email = LlamaServerModel.FileFor(KeptRules.Cleanup, Request("Rules. Notes for an email app."));

        Assert.StartsWith("slot0-", email);
        Assert.Equal(email, LlamaServerModel.FileFor(KeptRules.Cleanup, Request("Rules. Notes for an email app.", "another Dictation")));
        Assert.NotEqual(email, LlamaServerModel.FileFor(KeptRules.Cleanup, Request("Rules. Notes for a document.")));
        Assert.Equal("slot1", LlamaServerModel.FileFor(KeptRules.Mend, Request("Mending rules.")));
    }
}
