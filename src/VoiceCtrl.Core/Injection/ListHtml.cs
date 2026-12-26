using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace VoiceCtrl.Core.Injection;

/// <summary>
/// Gap B2 (ticket 18): a Dictation holding a list also goes on the clipboard as HTML, so Word,
/// Outlook and Docs paste real bullets instead of "- " characters. The plain text stays beside it
/// for every app that takes only that. Shaped to paste like plain text everywhere but the list
/// (measured in Word, 2026-11-26): a line is a div, since a p turns Word's font into Times New
/// Roman; lists have no margins; and the last line is bare, since a closing div adds an empty
/// paragraph in Word.
/// </summary>
internal static partial class ListHtml
{
    private const string ListStyle = " style=\"margin-top:0;margin-bottom:0\"";
    private const string ItemOpen = "<li style=\"margin:0\">";

    private const string FragmentStart = "<!--StartFragment-->";
    private const string FragmentEnd = "<!--EndFragment-->";

    /// <summary>The HTML for <paramref name="text"/>, or null when it holds no list, which pastes as
    /// plain text as before.</summary>
    public static string? Fragment(string text)
    {
        string[] lines = text.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
        if (!lines.Any(line => ListItem().IsMatch(line)))
        {
            return null;
        }

        var html = new StringBuilder();
        var open = new Stack<(int Indent, string Tag)>();
        for (int i = 0; i < lines.Length; i++)
        {
            if (ListItem().Match(lines[i]) is { Success: true } item)
            {
                AddItem(html, open, item);
                continue;
            }

            CloseLists(html, open, toDepth: 0);
            string line = lines[i];
            html.Append(i == lines.Length - 1 ? Escape(line)
                : line.Trim().Length == 0 ? "<div><br></div>"
                : "<div>" + Escape(line) + "</div>");
        }

        CloseLists(html, open, toDepth: 0);
        return html.ToString();
    }

    /// <summary>The text as the app shows it once <see cref="Fragment"/> pasted: each list item
    /// without its "- " or "1. ", which became a real bullet or number, one line per line (4.1 · 84).</summary>
    public static string Shown(string text) =>
        string.Join('\n', text.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n')
            .Select(line => ListItem().Match(line) is { Success: true } item ? item.Groups["text"].Value : line));

    /// <summary>The fragment as the Windows "HTML Format" clipboard data: a header of byte offsets
    /// into the UTF-8 text, then the page around the fragment.</summary>
    public static string ClipboardFormat(string fragment)
    {
        const string header = "Version:0.9\r\nStartHTML:{0:D10}\r\nEndHTML:{1:D10}\r\nStartFragment:{2:D10}\r\nEndFragment:{3:D10}\r\n";
        string before = "<html><body>" + FragmentStart;
        string after = FragmentEnd + "</body></html>";

        int startHtml = Encoding.UTF8.GetByteCount(string.Format(CultureInfo.InvariantCulture, header, 0, 0, 0, 0));
        int startFragment = startHtml + Encoding.UTF8.GetByteCount(before);
        int endFragment = startFragment + Encoding.UTF8.GetByteCount(fragment);
        int endHtml = endFragment + Encoding.UTF8.GetByteCount(after);

        return string.Format(CultureInfo.InvariantCulture, header, startHtml, endHtml, startFragment, endFragment) + before + fragment + after;
    }

    /// <summary>An item opens a list inside the item above when indented deeper, closes the deeper
    /// lists when it comes back out, and starts a new list where bullets turn into numbers.</summary>
    private static void AddItem(StringBuilder html, Stack<(int Indent, string Tag)> open, Match item)
    {
        int indent = item.Groups["indent"].Value.Length;
        string number = item.Groups["number"].Value;
        string tag = number.Length > 0 ? "ol" : "ul";

        while (open.Count > 1 && indent < open.Peek().Indent)
        {
            html.Append("</li></").Append(open.Pop().Tag).Append('>');
        }

        if (open.Count > 0 && indent <= open.Peek().Indent && open.Peek().Tag == tag)
        {
            html.Append("</li>");
        }
        else
        {
            if (open.Count > 0 && indent <= open.Peek().Indent)
            {
                html.Append("</li></").Append(open.Pop().Tag).Append('>');
            }

            string start = tag == "ol" && number != "1" ? $" start=\"{number}\"" : string.Empty;
            html.Append('<').Append(tag).Append(start).Append(ListStyle).Append('>');
            open.Push((indent, tag));
        }

        html.Append(ItemOpen).Append(Escape(item.Groups["text"].Value));
    }

    private static void CloseLists(StringBuilder html, Stack<(int Indent, string Tag)> open, int toDepth)
    {
        while (open.Count > toDepth)
        {
            html.Append("</li></").Append(open.Pop().Tag).Append('>');
        }
    }

    private static string Escape(string text) =>
        text.Replace("&", "&amp;", StringComparison.Ordinal)
            .Replace("<", "&lt;", StringComparison.Ordinal)
            .Replace(">", "&gt;", StringComparison.Ordinal);

    /// <summary>A list line as the layout writes it (PasteLayout): "- ", "* ", "• " or "1. ", "1) ",
    /// indented to nest.</summary>
    [GeneratedRegex(@"^(?<indent>[ \t]*)(?:(?<number>\d+)[.)]|[-*•])\s+(?<text>.*)$")]
    private static partial Regex ListItem();
}
