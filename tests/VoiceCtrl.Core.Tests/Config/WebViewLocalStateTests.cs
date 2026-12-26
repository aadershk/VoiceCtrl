using System.IO;
using System.Text.Json.Nodes;
using VoiceCtrl.Core.Config;
using Xunit;

namespace VoiceCtrl.Core.Tests.Config;

public sealed class WebViewLocalStateTests : IDisposable
{
    private readonly string _userData = Path.Combine(Path.GetTempPath(), $"voicectrl-test-webview-{Guid.NewGuid()}");

    private string LocalState => Path.Combine(_userData, "EBWebView", "Local State");

    public WebViewLocalStateTests() => Directory.CreateDirectory(Path.GetDirectoryName(LocalState)!);

    [Fact]
    public void RemovesOnlyTheProfileList()
    {
        File.WriteAllText(LocalState, """
            {"os_crypt":{"encrypted_key":"abc"},
             "profile":{"info_cache":{"Default":{"name":"Profile 1"}},"profiles_order":["Default"]},
             "user_experience_metrics":{"reporting_enabled":true}}
            """);

        Assert.True(WebViewLocalState.ForgetProfileList(_userData));

        var root = JsonNode.Parse(File.ReadAllText(LocalState))!.AsObject();
        Assert.Null(root["profile"]!["info_cache"]);
        Assert.Equal("Default", (string?)root["profile"]!["profiles_order"]![0]);
        Assert.Equal("abc", (string?)root["os_crypt"]!["encrypted_key"]);
        Assert.True((bool)root["user_experience_metrics"]!["reporting_enabled"]!);
    }

    [Fact]
    public void LeavesAFileWithoutAProfileListUntouched()
    {
        const string text = """{"profile":{"profiles_order":[]}}""";
        File.WriteAllText(LocalState, text);

        Assert.False(WebViewLocalState.ForgetProfileList(_userData));
        Assert.Equal(text, File.ReadAllText(LocalState));
    }

    [Fact]
    public void NoFileOrABrokenFile_DoesNothing()
    {
        Assert.False(WebViewLocalState.ForgetProfileList(_userData));

        File.WriteAllText(LocalState, "{not json");
        Assert.False(WebViewLocalState.ForgetProfileList(_userData));
        Assert.Equal("{not json", File.ReadAllText(LocalState));
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_userData, recursive: true);
        }
        catch (IOException)
        {
        }
    }
}
