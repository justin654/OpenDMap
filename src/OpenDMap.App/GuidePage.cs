using System.ComponentModel;
using System.Diagnostics;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using OpenDMap.Formats;

namespace OpenDMap.App;

/// <summary>The guide as a page for the browser. Of Markdown it knows only what docs/guide.md uses.</summary>
internal static class GuidePage
{
    private const string Style = """
        :root { color-scheme: light dark }
        body { font: 16px/1.5 system-ui, sans-serif; max-width: 46rem; margin: 2rem auto; padding: 0 1rem }
        nav { columns: 3 11rem }
        nav a { display: block }
        h2 { margin-top: 2.5rem }
        table { border-collapse: collapse; width: 100% }
        th, td { border-bottom: 1px solid #8886; padding: .35rem 1rem .35rem 0; text-align: left; vertical-align: top }
        code { background: #8883; border-radius: 3px; padding: 0 .3em }
        """;

    /// <summary>Shows the guide in the browser. Null, or why it can't.</summary>
    public static string? Open()
    {
        try
        {
            string page = Path.Combine(Path.GetTempPath(), "OpenDMap guide.html");
            File.WriteAllText(page, Html(EmbeddedText.Read("guide.md")));
            using var browser = Process.Start(new ProcessStartInfo(page) { UseShellExecute = true });
            return null;
        }
        catch (Exception e) when (FileProblems.OnDisk(e) || e is Win32Exception)
        {
            return $"The guide can't be opened. {e.Message}";
        }
    }

    internal static string Html(string markdown)
    {
        string[] blocks = markdown.Split("\n\n", StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var links = blocks.Where(b => b.StartsWith("## ")).Select((b, i) => $"<a href=\"#{i}\">{Inline(b[3..])}</a>");
        var page = new StringBuilder($"""
            <!DOCTYPE html>
            <html lang="en"><head><meta charset="utf-8" /><title>OpenDMap</title><style>{Style}</style></head><body>

            """);
        int parts = 0;
        foreach (string block in blocks)
            page.AppendLine(block switch
            {
                ['#', ' ', ..] => $"<h1>{Inline(block[2..])}</h1>\n<nav>{string.Concat(links)}</nav>",
                ['#', '#', ' ', ..] => $"<h2 id=\"{parts++}\">{Inline(block[3..])}</h2>",
                ['|', ..] => Table(block.Split('\n')),
                ['-', ' ', ..] => List("ul", block),
                ['1', '.', ' ', ..] => List("ol", block),
                _ => $"<p>{Inline(block)}</p>",
            });
        return page.Append("</body></html>\n").ToString();
    }

    private static string List(string kind, string block)
    {
        var items = Regex.Split(block, @"^(?:-|\d+\.) ", RegexOptions.Multiline).Skip(1).Select(i => $"<li>{Inline(i)}</li>");
        return $"<{kind}>{string.Concat(items)}</{kind}>";
    }

    /// <summary>The second line only divides the head from the rest. A head without words is left out.</summary>
    private static string Table(string[] lines)
    {
        string head = Row(lines[0], "th"), rows = string.Concat(lines.Skip(2).Select(l => Row(l, "td")));
        return $"<table>{(lines[0].Any(char.IsLetter) ? head : "")}{rows}</table>";

        static string Row(string line, string kind) =>
            $"<tr>{string.Concat(line.Trim('|').Split('|').Select(c => $"<{kind}>{Inline(c.Trim())}</{kind}>"))}</tr>";
    }

    private static string Inline(string text) =>
        Regex.Replace(Regex.Replace(WebUtility.HtmlEncode(text.Trim()), @"\*\*(.+?)\*\*", "<b>$1</b>", RegexOptions.Singleline),
            "`(.+?)`", "<code>$1</code>");
}
