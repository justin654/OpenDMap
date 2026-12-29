using System.Buffers.Binary;
using System.Text.Json;
using System.Text.RegularExpressions;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.LogicalTree;
using Avalonia.VisualTree;
using OpenDMap.App;
using OpenDMap.Editing;
using SkiaSharp;
using static OpenDMap.Tests.Hand;

namespace OpenDMap.Tests;

/// <summary>What people get beside the program itself: the guide, the notices, the icon, and a repository without game files.</summary>
public sealed class ReleaseTests
{
    private static readonly string Root = FindRoot();

    private static string FindRoot()
    {
        string folder = AppContext.BaseDirectory;
        while (!File.Exists(Path.Combine(folder, "OpenDMap.slnx")))
            folder = Path.GetDirectoryName(folder) ?? throw new InvalidOperationException("The tests don't run inside the repository.");
        return folder;
    }

    /// <summary>All files but those that are built.</summary>
    private static IEnumerable<string> Sources() => Directory.EnumerateFiles(Root, "*", SearchOption.AllDirectories)
        .Select(f => Path.GetRelativePath(Root, f).Replace('\\', '/'))
        .Where(f => !f.Split('/').Any(part => part is "bin" or "obj" or "artifacts" or "TestResults" or ".git" or ".vs"));

    [Fact]
    public void Markdown_becomes_a_page() => Assert.EndsWith("""
        <h1>Maps</h1>
        <nav><a href="#0">All &amp; more</a></nav>
        <h2 id="0">All &amp; more</h2>
        <p>Press <b>New
        map…</b>, not <code>&lt;b&gt;</code>.</p>
        <ul><li>one,
          in two lines</li><li>two</li></ul>
        <ol><li>first</li><li>second</li></ol>
        <table><tr><td>Size</td><td><code>[</code></td></tr></table>
        <table><tr><th>Key</th></tr><tr><td>-</td></tr></table>
        </body></html>

        """.ReplaceLineEndings("\n"), GuidePage.Html("""
        # Maps

        ## All & more

        Press **New
        map…**, not `<b>`.

        - one,
          in two lines
        - two

        1. first
        2. second

        | | |
        |---|---|
        | Size | `[` |

        | Key |
        |---|
        | - |
        """.ReplaceLineEndings("\n")).ReplaceLineEndings("\n"));

    [Fact]
    public void Nothing_of_the_guide_stays_markdown()
    {
        string page = GuidePage.Html(EmbeddedText.Read("guide.md"));
        Assert.DoesNotMatch(@"\*\*|`|\||\]\(|^#|^- ", page[page.IndexOf("<body>", StringComparison.Ordinal)..]);
        Assert.Equal(Regex.Count(page, "<h2"), Regex.Count(page, "<a href"));
    }

    [Fact]
    public Task The_guide_has_every_key() => PaintWindow.With("blend", (b, _) =>
    {
        string[] rows = [.. EmbeddedText.Read("guide.md").Split("## All keys")[1].Split('\n').Where(l => l.StartsWith('|'))];
        foreach (string[] act in b.Window.Acts.Select(a => a.Tip().Split("  ")))
            Assert.True(rows.Any(r => r.Contains(act[0]) && Regex.IsMatch(r, $@"(?<![\w+]){Regex.Escape(act[1])}(?!\w)")),
                $"{act[0]}, {act[1]}");
        return Task.CompletedTask;
    });

    [Fact]
    public Task About_shows_the_license_and_the_libraries() => PaintWindow.With("blend", async (b, _) =>
    {
        b.Key(Key.F1, Shift);
        var about = await b.Dialog<AboutDialog>();
        Headless.Shoot(about, "about");
        Assert.Contains("GNU GENERAL PUBLIC LICENSE", Shown());
        about.GetLogicalDescendants().OfType<TabControl>().Single().SelectedIndex = 1;
        Headless.Shoot(about, "about-libraries");
        Assert.Contains("Avalonia.Desktop", Shown());
        Press(about, Key.Escape);
        await Until(() => !about.IsVisible, "the window to close");

        string Shown() => about.GetVisualDescendants().OfType<ScrollViewer>().Select(v => v.Content).OfType<SelectableTextBlock>()
            .Single().Text!;
    });

    /// <summary>What the program is built with, as name/version.</summary>
    private static List<string> Libraries()
    {
        using var file = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "OpenDMap.deps.json")));
        return [.. file.RootElement.GetProperty("libraries").EnumerateObject()
            .Where(l => l.Value.GetProperty("type").GetString() == "package").Select(l => l.Name)];
    }

    [Fact]
    public void Every_library_is_in_the_notices()
    {
        string notices = EmbeddedText.Read("THIRD-PARTY-NOTICES.md");
        var names = Libraries().Select(l => l.Split('/')[0]).ToList();
        Assert.Contains("SkiaSharp", names);
        Assert.All(names, n => Assert.Matches($@"(?<![\w.]){Regex.Escape(n)}(?![\w]|\.\w)", notices));
    }

    [Fact]
    public void Every_library_has_its_license_file()
    {
        string packages = Environment.GetEnvironmentVariable("NUGET_PACKAGES")
            ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".nuget", "packages");
        Assert.All(Libraries().Select(l => l.ToLowerInvariant()), l => Assert.True(HasLicense(Path.Combine(packages, l))
            || HasLicense(Path.Combine(Root, "licenses", l.StartsWith("avalonia") ? "avalonia" : l.Split('/')[0])), l));

        static bool HasLicense(string folder) => Directory.Exists(folder) && Directory.EnumerateFiles(folder, "LICENSE*").Any();
    }

    [Fact]
    public void The_drawn_icons_have_their_license_too()
    {
        Assert.Contains("Paweł Kuna. MIT License.", EmbeddedText.Read("THIRD-PARTY-NOTICES.md"));
        Assert.Contains("Paweł Kuna", File.ReadAllText(Path.Combine(Root, "licenses/tabler-icons/LICENSE")));
        Assert.Contains("licenses/tabler-icons", File.ReadAllText(Path.Combine(Root, "scripts/release.sh")));
    }

    [Fact]
    public void The_icon_has_all_sizes()
    {
        byte[] icon = File.ReadAllBytes(Path.Combine(Root, "src/OpenDMap.App/Assets/icon.ico"));
        int[] sides = [.. Enumerable.Range(0, icon[4]).Select(i =>
        {
            var entry = icon.AsSpan(6 + 16 * i, 16);
            using var picture = SKBitmap.Decode(icon.AsSpan(BinaryPrimitives.ReadInt32LittleEndian(entry[12..]),
                BinaryPrimitives.ReadInt32LittleEndian(entry[8..])));
            Assert.Equal((entry[0], entry[1]), ((byte)picture.Width, (byte)picture.Height));
            return picture.Width;
        })];
        Assert.Equal([16, 20, 24, 32, 40, 48, 64, 128, 256], sides);
    }

    [Fact]
    public void No_file_of_a_game_is_in_the_repository() => Assert.DoesNotContain(Sources(), f => Path.GetExtension(f).ToLowerInvariant()
        is ".dmap" or ".pul" or ".pux" or ".scene" or ".ani" or ".dds" or ".tga" or ".msk" or ".wdf" or ".tpi" or ".tpd" or ".7z"
        or ".odmap");

    [Fact]
    public void Links_in_the_documents_lead_somewhere()
    {
        var links = from page in Sources().Where(f => f.EndsWith(".md"))
                    from Match link in Regex.Matches(File.ReadAllText(Path.Combine(Root, page)), @"\]\((?!https?:)([^)#]+)")
                    select (Page: page, To: link.Groups[1].Value);
        Assert.All(links, l => Assert.True(File.Exists(Path.Combine(Root, Path.GetDirectoryName(l.Page)!, l.To)), $"{l.Page}: {l.To}"));
    }
}
