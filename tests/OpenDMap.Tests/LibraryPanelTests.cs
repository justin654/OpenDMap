using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using OpenDMap.App;
using OpenDMap.Editing;
using OpenDMap.Rendering;
using static OpenDMap.Tests.TextureHelpers;

namespace OpenDMap.Tests;

/// <summary>The panel with the things to place, and among them those the user has imported.</summary>
public sealed class LibraryPanelTests : IDisposable
{
    private static readonly OwnThing Tree = Statue with { Name = "my tree", Table = "ani/odm-00000000000000ee.json" };

    private readonly TinyClient tiny = TinyClient.WithGrounds(TinyKind.Json);
    public void Dispose() => tiny.Dispose();

    private sealed record Shown(Window Window, LibraryPanel Panel, Library Library)
    {
        public Tile[] Tiles => Browser.Tiles(Panel);
        public string[] Names
        {
            get
            {
                Dispatcher.UIThread.RunJobs(); // a change of the text is told a moment later
                Window.UpdateLayout();
                return Browser.Names(Panel);
            }
        }
        public void Choose(string group) => Browser.Choose(Window, Panel, group);
        public string Tip(string name) => (string)ToolTip.GetTip(Browser.Find(Window, Panel, name))!;

        public void WithStatue() => Panel.Map =
            Panel.Map! with { Objects = [.. Panel.Map.Objects, new(Placed.NewId(), Statue.OnMap() with { X = 5, Y = 5 })] };
        public void WithoutStatue() => Panel.Map = Panel.Map! with { Objects = Panel.Map.Objects[..^1] };

        /// <summary>What the right button offers on a picture.</summary>
        public MenuItem Menu(string name)
        {
            var at = Browser.Find(Window, Panel, name).TranslatePoint(new(20, 20), Window)!.Value;
            Window.MouseDown(at, MouseButton.Right);
            Window.MouseUp(at, MouseButton.Right);
            Window.UpdateLayout();
            return Assert.Single(Window.GetVisualDescendants().OfType<MenuItem>(), m => m.IsEffectivelyVisible);
        }
    }

    /// <summary>The panel with a map that has two objects of its own. It doesn't have the library of the client yet.</summary>
    private Task WithPanel(Func<Shown, Task> test) => Headless.Run(async () =>
    {
        var client = tiny.Open();
        var library = await Task.Run(() => Library.Gather(client, null, Stop));
        using var pictures = new Thumbnails(client);
        var panel = new LibraryPanel { Map = State(client, "plain") with { Own = [Snow, Statue, Tree] }, Pictures = pictures };
        DockPanel.SetDock(panel.Tools, Dock.Top);
        var window = new Window { Width = 700, Height = 900, Content = new DockPanel { Children = { panel.Tools, panel } } };
        window.Show();
        window.UpdateLayout();
        await test(new(window, panel, library));
        window.Close();
    });

    [Fact]
    public Task Own_objects_come_first_in_the_library() => WithPanel(s =>
    {
        Assert.Contains("Reading all maps…", Hand.Read(s.Window));
        Assert.Equal(["statue", "my tree"], s.Names); // also while the client is still looked through
        s.Choose("In this map");
        Assert.Empty(s.Names);
        s.WithStatue();
        Assert.Equal(["statue"], s.Names);
        s.WithoutStatue();
        s.Choose("All");
        s.Panel.Library = s.Library;
        Assert.Equal(["statue", "my tree"], s.Names.Take(2));
        Assert.DoesNotContain("Exit", s.Names);
        s.Panel.Tools.Search.Text = "tree";
        Assert.Equal(["my tree", "Tree"], s.Names);
        s.Panel.Tools.Search.Text = "";
        s.Panel.Map = null;
        Assert.DoesNotContain("statue", s.Names);
        return Task.CompletedTask;
    });

    [Fact]
    public Task Every_kind_has_its_group() => WithPanel(s =>
    {
        s.Panel.Library = s.Library;
        int Of(LibraryKind kind) => s.Library.Find("", kind).Count;
        int all = s.Library.Find("").Count(i => i.Kind != LibraryKind.Exit);
        int inMapCount = s.Library.Find("", onlyOn: s.Panel.Map).Count(i => i.Kind != LibraryKind.Exit);
        Assert.Equal([("All", all + 2), ("In this map", inMapCount), ("Own", 2), ("Presets", 0),
            ("Recent", 0), ("Pictures", Of(LibraryKind.Picture) + 2), ("Scenes", Of(LibraryKind.Scene)), ("Effects", Of(LibraryKind.Effect)),
            ("Sounds", Of(LibraryKind.Sound))], Browser.Counts(s.Panel));
        Assert.Equal(all + 2, s.Names.Length);
        foreach (var (group, kind) in ((string, LibraryKind)[])[("Scenes", LibraryKind.Scene), ("Effects", LibraryKind.Effect),
            ("Sounds", LibraryKind.Sound)])
        {
            s.Choose(group);
            Assert.NotEmpty(s.Names);
            Assert.Equal(s.Library.Find("", kind).Select(i => i.Title), s.Names);
            Assert.All(s.Tiles, t => Assert.Equal(kind == LibraryKind.Sound, t.Look!.Beside is not null)); // a line for sounds only
        }
        s.Choose("Pictures");
        Assert.Equal(["statue", "my tree", .. s.Library.Find("", LibraryKind.Picture).Select(i => i.Title)], s.Names);
        s.Choose("Own");
        Assert.Equal(["statue", "my tree"], s.Names);
        s.WithStatue();
        s.Choose("In this map");
        Assert.Equal("statue", s.Names[0]);
        Assert.Single(s.Names, "statue");
        var there = s.Library.Find("", onlyOn: s.Panel.Map).Where(i => i.Kind != LibraryKind.Exit).ToList();
        Assert.Equal(there.Count, s.Names.Length);
        Assert.DoesNotContain("Exit", s.Names);
        Assert.Equal(["Pictures", "Scenes", "Effects", "Sounds"], ["Pictures", .. Browser.Heads(s.Panel)]);
        Headless.Shoot(s.Window, "library-tiny");
        return Task.CompletedTask;
    });

    [Fact]
    public Task The_tip_says_what_there_is_to_know() => WithPanel(s =>
    {
        s.Panel.Library = s.Library;
        Assert.Equal("statue\nOwn", s.Tip("statue"));
        var tree = s.Library.Find("tree", LibraryKind.Picture)[0];
        Assert.Equal($"Tree\n{tree.Table}\nPicture, {tree.Uses} times", s.Tip("Tree"));
        var sound = s.Library.Find("", LibraryKind.Sound)[0];
        Assert.StartsWith($"{sound.Name}\nSound, ", s.Tip(sound.Title));
        return Task.CompletedTask;
    });

    [Fact]
    public Task Own_ones_are_chosen_and_deleted() => WithPanel(async s =>
    {
        var gone = new List<OwnThing>();
        LibraryItem? chosen = null;
        int imports = 0;
        s.Panel.DeleteWanted += gone.Add;
        s.Panel.Chosen += item => chosen = item;
        s.Panel.ImportWanted += () => imports++;
        Hand.Click(s.Window, s.Panel.Tools.Import);
        Assert.Equal(1, imports);
        s.WithStatue();
        Hand.Click(s.Window, Browser.Find(s.Window, s.Panel, "statue"));
        Assert.Equal(Statue.OnMap(), chosen!.Example);
        var used = s.Menu("statue");
        Assert.False(used.IsEnabled);
        Hand.Press(s.Window, Key.Escape);
        await Until(() => !s.Window.GetVisualDescendants().Contains(used), "the menu to close");
        s.WithoutStatue();
        Hand.Click(s.Window, s.Menu("statue"));
        Assert.Equal([Statue], gone);
    });

    [Fact]
    public Task What_was_placed_last_comes_first_once_it_is_put_away() => WithPanel(s =>
    {
        s.Panel.Library = s.Library;
        string[] before = s.Names;
        var bush = s.Library.Find("bush")[0];
        s.Panel.Used(bush.Example);
        Assert.Equal(before, s.Names); // nothing moves under the mouse
        Assert.Equal(["Bush"], Browser.Chosen(s.Panel));
        s.Panel.PutAway();
        Assert.Equal(["Bush", .. before.Except(["Bush"])], s.Names);
        Assert.Empty(Browser.Chosen(s.Panel));
        s.Choose("Recent");
        Assert.Equal(["Bush"], s.Names);
        s.Panel.Used(s.Library.Find("tree")[0].Example);
        Assert.Equal(["Bush", "Tree"], s.Names);
        s.Panel.PutAway();
        Assert.Equal(["Tree", "Bush"], s.Names);
        return Task.CompletedTask;
    });

    /// <summary>All of this can come before the panel is laid out again.</summary>
    [Fact]
    public Task Pictures_that_are_on_their_way_out_are_not_touched() => WithPanel(s =>
    {
        s.Panel.Library = s.Library;
        s.Window.UpdateLayout();
        var dragged = new List<string>();
        s.Panel.Dragged += (item, _) => dragged.Add(item.Name);
        var at = s.Tiles[^1].TranslatePoint(new(20, 20), s.Window)!.Value;
        s.Panel.Used(s.Library.Find("bush")[0].Example);
        s.Window.MouseMove(at);
        s.Window.MouseDown(at, MouseButton.Left);
        s.Panel.Library = null;
        s.Panel.PutAway();
        s.Window.MouseMove(at + new Point(30, 0), RawInputModifiers.LeftMouseButton);
        s.Window.MouseUp(at + new Point(30, 0), MouseButton.Left);
        Assert.Empty(dragged);
        Assert.Equal(["statue", "my tree"], s.Names);
        return Task.CompletedTask;
    });

    /// <summary>A large client has about as many.</summary>
    [Fact]
    public Task Of_thousands_only_those_in_view_exist()
    {
        const int many = 5000;
        tiny.Write("ini/3DEffect.ini", Encoding.ASCII.GetBytes(string.Concat(
            Enumerable.Range(0, many).Select(i => $"[many{i:0000}]\r\n"))));
        return WithPanel(s =>
        {
            s.Panel.Library = s.Library;
            Assert.True(s.Library.Find("").Count > many);
            Assert.InRange(s.Names.Length, 20, 80);
            var grid = Browser.Grid(s.Panel);
            var sheet = s.Panel.GetVisualDescendants().OfType<TileSheet>().Single();
            foreach (double part in (double[])[0.2, 0.8, 0.5, 1])
            {
                grid.Offset = new(0, part * (grid.Extent.Height - grid.Viewport.Height));
                Assert.NotEmpty(s.Names);
                Assert.InRange(sheet.Children.Count, 20, 80);
            }
            grid.Offset = default;
            var at = s.Tiles[0].TranslatePoint(new(20, 20), s.Window)!.Value;
            foreach (int turn in (int[])[-1, -1, -2, 1])
            {
                s.Window.MouseWheel(at, new(0, turn));
                Assert.Contains(grid.Offset.Y, sheet.Lines.Stops); // no line is cut off above
            }
            Assert.True(grid.Offset.Y > 0);
            var looks = s.Tiles.Select(t => t.Look).ToArray();
            s.Panel.PutAway(); // as with every change of the tool
            Assert.Equal(looks, s.Tiles.Select(t => t.Look), ReferenceEqualityComparer.Instance);
            s.Panel.Tools.Search.Text = "many49";
            Assert.Equal("many4900", s.Names[0]); // from the top again
            return Task.CompletedTask;
        });
    }
}
