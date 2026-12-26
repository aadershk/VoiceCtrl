using System.Text;
using VoiceCtrl.Core.Injection;

namespace VoiceCtrl.Core.Tests.Injection;

/// <summary>Gap B2 (ticket 18): a Dictation with a list also goes on the clipboard as HTML, so Word,
/// Outlook and Docs make real bullets of it. Lines are divs (a p turns Word's font to Times New
/// Roman), lists have no margins, and the last line is bare (a closing div adds an empty paragraph
/// in Word). Measured in Word on 2026-11-26.</summary>
public class ListHtmlTests
{
    private const string Tight = " style=\"margin-top:0;margin-bottom:0\"";
    private const string Item = "<li style=\"margin:0\">";

    [Theory]
    [InlineData("Just one sentence.")]
    [InlineData("Two lines\nwithout a list.")]
    [InlineData("I'll be there at 3 - maybe 4.")]
    public void TextWithoutAList_HasNoHtml(string text) => Assert.Null(ListHtml.Fragment(text));

    [Fact]
    public void BulletList_BecomesAnUnorderedList()
    {
        string? html = ListHtml.Fragment("Plan for tomorrow:\n- check the schedule\n- send the roster\nThanks.");

        Assert.Equal(
            $"<div>Plan for tomorrow:</div><ul{Tight}>{Item}check the schedule</li>{Item}send the roster</li></ul>Thanks.",
            html);
    }

    [Fact]
    public void NumberedList_BecomesAnOrderedList_FromItsFirstNumber()
    {
        string? html = ListHtml.Fragment("Steps:\n3. open the file\n4. save it");

        Assert.Equal($"<div>Steps:</div><ol start=\"3\"{Tight}>{Item}open the file</li>{Item}save it</li></ol>", html);
    }

    [Fact]
    public void NestedItems_SitInsideTheirGroup()
    {
        string? html = ListHtml.Fragment("- Anna:\n  - Book the flights\n  - Renew her passport\n- Ben:\n  - Rent the car");

        Assert.Equal(
            $"<ul{Tight}>{Item}Anna:<ul{Tight}>{Item}Book the flights</li>{Item}Renew her passport</li></ul></li>" +
            $"{Item}Ben:<ul{Tight}>{Item}Rent the car</li></ul></li></ul>",
            html);
    }

    [Fact]
    public void BlankLines_StayAsEmptyLines()
    {
        string? html = ListHtml.Fragment("Hi Sarah,\n\nThe plan:\n\n- one\n- two\n\nThanks,\nAlex");

        Assert.Equal(
            $"<div>Hi Sarah,</div><div><br></div><div>The plan:</div><div><br></div><ul{Tight}>{Item}one</li>{Item}two</li></ul>" +
            "<div><br></div><div>Thanks,</div>Alex",
            html);
    }

    [Fact]
    public void BulletsThenNumbers_AreTwoLists()
    {
        string? html = ListHtml.Fragment("- a\n1. b");

        Assert.Equal($"<ul{Tight}>{Item}a</li></ul><ol{Tight}>{Item}b</li></ol>", html);
    }

    [Fact]
    public void Text_IsEscaped()
    {
        string? html = ListHtml.Fragment("- R&D <team>\n- \"quotes\" stay");

        Assert.Equal($"<ul{Tight}>{Item}R&amp;D &lt;team&gt;</li>{Item}\"quotes\" stay</li></ul>", html);
    }

    [Fact]
    public void ClipboardFormat_PointsAtTheFragment_InUtf8Bytes()
    {
        string fragment = $"<ul{Tight}>{Item}café “naïve”</li></ul>";

        string clipboard = ListHtml.ClipboardFormat(fragment);

        byte[] bytes = Encoding.UTF8.GetBytes(clipboard);
        int startHtml = Offset(clipboard, "StartHTML");
        int endHtml = Offset(clipboard, "EndHTML");
        int startFragment = Offset(clipboard, "StartFragment");
        int endFragment = Offset(clipboard, "EndFragment");
        Assert.Equal(fragment, Encoding.UTF8.GetString(bytes, startFragment, endFragment - startFragment));
        Assert.StartsWith("<html>", Encoding.UTF8.GetString(bytes, startHtml, endHtml - startHtml));
        Assert.Equal(bytes.Length, endHtml);
        Assert.StartsWith("Version:0.9\r\n", clipboard);
    }

    private static int Offset(string clipboard, string name)
    {
        string line = clipboard.Split("\r\n").First(l => l.StartsWith(name + ":", StringComparison.Ordinal));
        return int.Parse(line[(name.Length + 1)..], System.Globalization.CultureInfo.InvariantCulture);
    }
}
