using System.IO;
using System.Text;
using VoiceCtrl.Core.Personalization;
using Xunit;

namespace VoiceCtrl.Core.Tests.Personalization;

/// <summary>Sandbox copies of each list's format; the user's real files are never read in tests.</summary>
public class SpellCheckWordsTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), $"VoiceCtrlTests_{Path.GetRandomFileName()}");

    public SpellCheckWordsTests() => Directory.CreateDirectory(_directory);

    public void Dispose()
    {
        try
        {
            Directory.Delete(_directory, recursive: true);
        }
        catch (IOException)
        {
        }

        GC.SuppressFinalize(this);
    }

    private static byte[] Utf16WithMark(string text) => [0xFF, 0xFE, .. Encoding.Unicode.GetBytes(text)];

    [Fact]
    public void Windows_lists_are_utf16_with_a_language_line()
    {
        Assert.Equal(["Aadersh", "Kubernetes"], SpellCheckWords.Parse(Utf16WithMark("#LID 1033\r\nAadersh\r\nKubernetes\r\n")));
    }

    [Fact]
    public void Word_lists_are_utf16_and_may_hold_comments()
    {
        Assert.Equal(["Schiphol"], SpellCheckWords.Parse(Utf16WithMark("!comment\r\nSchiphol\r\n\r\n")));
    }

    [Fact]
    public void Browser_lists_are_utf8_and_end_with_a_checksum()
    {
        byte[] content = Encoding.UTF8.GetBytes("Aadersh\nVoiceCtrl\nchecksum_v1 = 0123456789abcdef0123456789abcdef");

        Assert.Equal(["Aadersh", "VoiceCtrl"], SpellCheckWords.Parse(content));
    }

    [Fact]
    public void Accented_names_survive_either_encoding()
    {
        Assert.Equal(["Zoë"], SpellCheckWords.Parse(Utf16WithMark("Zoë\r\n")));
        Assert.Equal(["Zoë"], SpellCheckWords.Parse(Encoding.UTF8.GetBytes("Zoë\n")));
    }

    [Fact]
    public void Every_list_is_found_and_a_missing_folder_is_no_error()
    {
        string roaming = Path.Combine(_directory, "Roaming");
        string local = Path.Combine(_directory, "Local");
        string[] expected =
        [
            Write(Path.Combine(roaming, "Microsoft", "Spelling", "neutral", "default.dic")),
            Write(Path.Combine(roaming, "Microsoft", "Spelling", "en-US", "default.dic")),
            Write(Path.Combine(roaming, "Microsoft", "UProof", "CUSTOM.DIC")),
            Write(Path.Combine(local, "Google", "Chrome", "User Data", "Default", "Custom Dictionary.txt")),
            Write(Path.Combine(local, "Google", "Chrome", "User Data", "Profile 1", "Custom Dictionary.txt")),
        ];
        Write(Path.Combine(roaming, "Microsoft", "Spelling", "neutral", "default.exc"));

        List<string> found = [.. SpellCheckWords.Files(roaming, local)];

        Assert.Equal(expected.Order(), found.Order());
    }

    [Fact]
    public void An_unreadable_list_is_skipped()
    {
        string good = Path.Combine(_directory, "good.dic");
        File.WriteAllBytes(good, Utf16WithMark("Aadersh\r\n"));

        Assert.Equal(["Aadersh"], SpellCheckWords.Read([Path.Combine(_directory, "missing.dic"), good]));
    }

    private static string Write(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, Utf16WithMark("Word\r\n"));
        return path;
    }
}
