using System.IO.Compression;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Media.Imaging;
using Avalonia.VisualTree;
using OpenDMap.App;
using OpenDMap.Editing;
using OpenDMap.Formats;
using SkiaSharp;
using static OpenDMap.Tests.Hand;

namespace OpenDMap.Tests;

/// <summary>A map is changed, copied or made, and goes into a client.</summary>
public sealed class JourneyTests : JourneyTestBase
{
    private static DMapFile Changed(DMapFile map, Func<int, int, bool> blocked, params MapObject[] objects) =>
        new(map.Head, map.Ground, map.Width, map.Height,
            [.. map.Cells.Select((c, i) => blocked(i % map.Width, i / map.Width) ? c with { Blocked = 1 } : c)],
            map.Exits, map.GroundObjects, [.. objects], map.Layers);

    /// <summary>How much of the small map is as dark as a tree.</summary>
    private static int TreesInOverview(WindowFixture b)
    {
        using var file = new MemoryStream();
        ((Bitmap)b.Get<Image>("OverviewImage").Source!).Save(file, new PngBitmapEncoderOptions());
        using var picture = SKBitmap.Decode(file.ToArray());
        return picture.Pixels.Count(p => p is { Red: < 20, Green: > 60 and < 130, Blue: < 20 });
    }

    /// <summary>Numbered pictures of a journey.</summary>
    private sealed class Shots(WindowFixture b, bool wanted)
    {
        private int taken;

        public void Take(string name, Window? window = null)
        {
            taken++;
            if (wanted)
                Headless.Shoot(window ?? b.Window, $"{taken:00}-{name}");
        }
    }

    private static async Task PlaceTree(WindowFixture b, TinyKind kind, Shots shots)
    {
        b.Get<SmallMap>("Overview").Delay = TimeSpan.FromMilliseconds(1);
        await Until(() => b.Get<Image>("OverviewImage").Source is not null, "the small map");
        int trees = TreesInOverview(b);
        Assert.InRange(trees, 1, 2000);
        b.Press("PlaceButton");
        await b.Pick("Tree");
        b.Move(b.At(14, 3));
        await Task.Delay(100); // the small pictures
        shots.Take("placing");
        b.Click(b.At(14, 3));
        b.Click(b.At(15, 8), MouseButton.Right); // enough
        await b.Settled();
        // without a list the size of the ground is guessed, and here it is taken for one too small to reach the tree
        if (kind != TinyKind.NoList)
            await Until(() => TreesInOverview(b) > trees * 1.3, "the third tree in the small map");
    }

    /// <summary>The check knows the exit that can't be reached any more, a click leads there, and once it is free all is well.</summary>
    private static async Task FreeTheExit(WindowFixture b, Shots shots)
    {
        b.Press("CheckButton");
        var check = await b.Dialog<CheckDialog>();
        await Until(() => Read(check).Contains("This exit is on a blocked cell."), "the check");
        check.UpdateLayout();
        shots.Take("check", check);
        Click(check, check.GetVisualDescendants().OfType<TextBlock>().Single(t => t.Text == "This exit is on a blocked cell."));
        Assert.Equal([b.State.Exits[0].Id], b.Editor.Selection);
        Assert.Equal(b.State.Places.CellMiddle(3, 3), b.View.Middle);
        shots.Take("exit");
        b.Key(Key.B);
        b.Click(b.At(3, 3), MouseButton.Right);
        b.Key(Key.S, Ctrl);
        await b.Ready();
        Assert.Equal("plain - OpenDMap", b.Window.Title);
        b.Key(Key.F8);
        await Until(() => !check.IsVisible, "the first list to go");
        check = await b.Dialog<CheckDialog>();
        await Until(() => Read(check).Contains("No new problems") || Read(check).Contains("No problems"), "the check");
        Press(check, Key.Escape);
    }

    [Theory, ClassData(typeof(AllKinds))]
    public Task A_tree_and_blocked_cells_go_into_the_client_and_out_again(TinyKind kind) => Headless.Run(async () =>
    {
        using var client = new TinyClient(kind);
        using var b = new WindowFixture(null, realDialogs: true);
        var before = client.Game();
        var shots = new Shots(b, kind == TinyKind.Json);
        await b.Ready();
        shots.Take("start");
        b.Pickers.Client = client.Folder;
        b.Press("OpenButton");
        await Until(() => b.Get<ListBox>("MapList").ItemCount == 3, "the client");
        await b.Ready();
        shots.Take("client");
        await Open(b, "plain");
        shots.Take("map");

        await PlaceTree(b, kind, shots);
        b.Press("BlockedButton");
        b.Drag(b.At(1, 3), b.At(6, 3));
        shots.Take("blocked");
        b.Pickers.SavePlace = In("work.odmap");
        b.Press("SaveButton");
        await b.Ready();
        Assert.Equal("plain - OpenDMap", b.Window.Title);
        await FreeTheExit(b, shots);

        b.Press("InstallButton");
        var install = await b.Dialog<InstallDialog>();
        await Until(() => Works(install, "Install"), "the preview");
        install.UpdateLayout();
        shots.Take("install", install);
        Assert.Equal(kind != TinyKind.NoList, Read(install).Contains("Also changes map 1036, which uses the same file."));
        TinyClient.AssertSame(before, client.Game(), "only looked at");
        await Click(install, "Install");
        await b.Ready();
        shots.Take("installed");
        Assert.Equal("plain is in the client. Restart the game to see it.", b.Get<TextBlock>("BarText").Text);
        var map = TinyClient.Map();
        byte[] wanted = Changed(map, (x, y) => y == 3 && x is >= 1 and <= 6 and not 3, [TinyClient.Picture("Tree", 14, 3), .. map.Objects])
            .Write();
        AssertOnlyPlainChanged(client, before, wanted);

        b.Press("BarButton");
        await b.Ready();
        shots.Take("put-back");
        Assert.Equal("plain is put back in the client.", b.Get<TextBlock>("BarText").Text);
        TinyClient.AssertSame(before, client.Game(), "put back");
        await b.Close(); // all is saved, so it asks nothing
        Assert.Equal(wanted, MapProject.Open(In("work.odmap"), () => false) is var saved ? saved.MapBytes(saved.Editor.State) : []);
        Assert.False(Directory.Exists(b.Autosaves) && Directory.EnumerateFiles(b.Autosaves).Any());
    });

    private static void AssertOnlyPlainChanged(TinyClient client, Dictionary<string, byte[]> before, byte[] wanted)
    {
        string[] forms = [.. before.Keys.Where(f => f.StartsWith("map/map/plain."))];
        Assert.Equal(client.Kind == TinyKind.Twins ? 2 : 1, forms.Length);
        Assert.All(forms, f => Assert.Equal(wanted, MapIn(client, f)));
        var now = client.Game();
        TinyClient.AssertSame(before.ToDictionary(f => f.Key, f => forms.Contains(f.Key) ? now[f.Key] : f.Value), now, "installed");
    }

    private static async Task CopyCaveAsGlade(WindowFixture b)
    {
        await Open(b, "cave");
        await b.Menu("Copy under a new number…");
        var copy = await b.Dialog<CopyMapDialog>();
        Assert.Equal("cave2", Named<TextBox>(copy, "NameBox").Text);
        Hand.Type(copy, Named<TextBox>(copy, "NameBox"), "glade");
        Hand.Type(copy, Named<TextBox>(copy, "NumberBox"), "12345");
        Press(copy, Key.Enter);
        await Until(() => b.Map.Project.Info.Name == "glade", "the copy");
        await b.Ready();
    }

    /// <summary>Both installs go back from the list, the newer one first.</summary>
    private static async Task PutBothBack(WindowFixture b, Action between)
    {
        await b.Menu("Installs…");
        var installs = await b.Dialog<InstallsDialog>();
        await Click(installs, "Put the old files back");
        await Until(() => Read(installs).Contains("glade is as it was before."), "the newer one");
        between();
        Press(installs, Key.Down);
        await Until(() => Read(installs).Contains("Deleted, it was new."), "the older one");
        await Click(installs, "Put the old files back");
        await Until(() => Read(installs).Contains("glade is as it was before."), "the older one");
        await Click(installs, "Close");
        await b.Ready();
    }

    [Theory, ClassData(typeof(AllKinds))]
    public Task A_map_is_copied_edited_and_installed(TinyKind kind) => Headless.Run(async () =>
    {
        using var client = TinyClient.WithLooks(kind);
        using var b = new WindowFixture(client.Folder, realDialogs: true);
        var before = client.Game();
        await CopyCaveAsGlade(b);
        Assert.Equal("glade * - OpenDMap", b.Window.Title);

        b.Press("TrueSizeButton");
        b.Press("SelectButton");
        b.Drag(b.At(5, 5, TinyClient.TreeMiddle), b.At(9, 11, TinyClient.TreeMiddle));
        await b.Settled();
        b.Click(b.At(8, 6, TinyClient.TreeMiddle));
        b.Key(Key.Delete);
        b.Press("BlockedButton");
        b.Drag(b.At(4, 14), b.At(7, 14));
        await b.Settled();
        await Install(b);
        b.Picture($"journey-copy-{kind}");

        // the client has both maps, the copy with its own .OtherData
        string file = client.FileOf("glade");
        var cave = TinyClient.Map(TinyClient.NewestVersion(kind));
        byte[] Wanted(int free) =>
            Changed(cave, (x, y) => y == 14 && x is >= 4 and <= 7 && x != free,
            [TinyClient.Picture("Tree", 9, 11), .. cave.Objects.Skip(2)]).Write();
        Assert.Equal(Wanted(-1), MapIn(client, file));
        if (cave.Version == 1006)
            Assert.Equal(TinyClient.LooksText(trees: 0), System.Text.Encoding.ASCII.GetString(client.Read("map/map/glade.OtherData")));
        string? list = kind switch { TinyKind.Json => "ini/GameMap.json", TinyKind.NoList => null, _ => "ini/GameMap.dat" };
        Assert.All(before.Where(f => f.Key != list), f => Assert.Equal(f.Value, client.Read(f.Key)));
        MapEntry[] Rows() => list is null ? [] : [.. MapList.Read(client.Read(list), kind == TinyKind.Json)];
        if (list is not null)
            Assert.Equal([.. MapList.Read(before[list], kind == TinyKind.Json), new MapEntry(12345, file, 256)], Rows());
        b.Get<TextBox>("SearchBox").Text = "";
        await Until(() => (b.Get<ListBox>("MapList").SelectedItem as MapItem)?.Name == "glade", "the copy in the list");

        // a second time it is a map of the client like any other
        var rows = Rows();
        b.Click(b.At(5, 14), MouseButton.Right);
        await Install(b);
        Assert.Equal(Wanted(5), MapIn(client, file));
        Assert.Equal(rows, Rows());

        await PutBothBack(b, () => Assert.Equal(Wanted(-1), MapIn(client, file)));
        TinyClient.AssertSame(before, client.Game(), "put back");
        Assert.DoesNotContain(b.Get<ListBox>("MapList").Items.OfType<MapItem>(), m => m.Name == "glade");
        Assert.False(b.Get<Border>("Bar").IsVisible);
        await CloseWithoutSaving(b); // the work itself is still here
    });

    /// <summary>Four things, an exit and a hill.</summary>
    private static async Task Fill(WindowFixture b)
    {
        b.Press("PlaceButton");
        foreach (var (name, x, y) in new[] { ("Tree", 18, 14), ("map/scene/house.scene", 23, 17), ("fire", 20, 18),
            ("sound/water.wav", 17, 17) })
        {
            await b.Pick(name);
            b.Click(b.At(x, y));
        }
        b.Press("ExitButton");
        b.Click(b.At(21, 13));
        await b.Settled();
        b.Window.UpdateLayout();
        Hand.Type(b.Window, b.Field("Number"), "7");
        b.Key(Key.Enter);
        b.Press("HeightsButton");
        b.Press("AreaButton");
        b.Type("ValueBox", "15");
        b.Drag(b.At(18, 16), b.At(20, 14));
    }

    private static async Task Export(WindowFixture b, string zip)
    {
        b.Press("ExportButton");
        var export = await b.Dialog<ExportDialog>();
        export.Pick = _ => Task.FromResult<string?>(zip);
        await Until(() => Works(export, "As a ZIP file…"), "the files");
        await Click(export, "As a ZIP file…");
        await Until(() => Read(export).Contains("Exported to " + zip), "the ZIP");
        await Click(export, "Close");
        await b.Ready();
    }

    [Theory, ClassData(typeof(AllKinds))]
    public Task A_new_map_is_filled_and_exported(TinyKind kind) => Headless.Run(async () =>
    {
        using var client = new TinyClient(kind);
        using var b = new WindowFixture(client.Folder, realDialogs: true);
        var before = client.Files();
        await Until(() => b.Get<ListBox>("MapList").ItemCount > 0, "the client");
        await b.Ready();
        await b.Menu("New map…");
        var wanted = await b.Dialog<NewMapDialog>();
        wanted.KeyTextInput("meadow"); // the name has the focus
        Hand.Type(wanted, Named<TextBox>(wanted, "WidthBox"), "40");
        Hand.Type(wanted, Named<TextBox>(wanted, "HeightBox"), "30");
        await Click(wanted, "Make the map");
        await Until(() => b.View.Map is not null, "the new map");
        await b.Ready();
        Assert.Equal("meadow * - OpenDMap", b.Window.Title);
        b.Press("TrueSizeButton");

        await Fill(b);
        b.Picture($"journey-new-{kind}");
        var state = b.State;
        Assert.Equal([new Exit(21, 13, 7)], state.Exits.Select(p => p.Thing));
        Assert.Equal(4, state.Objects.Length);
        Assert.Equal(9, state.Cells.ToArray().Count(c => c.Height == 15));

        await Export(b, In("meadow.zip"));
        TinyClient.AssertSame(before, client.Files(), "exported");

        // unpacked over another client of this kind it is there
        using var other = new TinyClient(kind);
        ZipFile.ExtractToDirectory(In("meadow.zip"), other.Folder, overwriteFiles: true);
        Assert.Equal(state.ToFile().Write(), MapIn(other, other.FileOf("meadow")));
        b.Pickers.Client = other.Folder;
        b.Pickers.SavePlace = In("meadow.odmap");
        await b.Menu("Open a client folder…");
        await Until(() => b.Window.OwnedWindows.Count == 1, "the question");
        await Click(Child(b.Window), "Save");
        await Until(() => ToolTip.GetTip(b.Get<TextBlock>("TitleText")) as string == other.Folder, "the other client");
        Assert.True(File.Exists(In("meadow.odmap")));
        await Open(b, "meadow");
        Assert.Empty(b.Map.Scene.Missing);
        Assert.Equal(kind == TinyKind.NoList ? [] : [10000u], b.Map.Item!.Numbers);
        await b.Close();
    });
}
