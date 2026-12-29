using System.Reflection;
using System.Text;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using OpenDMap.App;
using OpenDMap.Editing;
using OpenDMap.Formats;
using static OpenDMap.Tests.Hand;

namespace OpenDMap.Tests;

/// <summary>What people do while the window is still at work. Each of these went wrong once.</summary>
public sealed class BusyWindowTests
{
    private static void Large(TinyClient c) => c.WriteMap("plain", TinyClient.Map(1004, 2028, 2028), twin: false);
    /// <summary>It takes a moment to open, long enough to do something meanwhile.</summary>
    private static void Slow(TinyClient c) =>
        c.Write("ini/package.ini", Encoding.ASCII.GetBytes(string.Concat(Enumerable.Repeat("nothing/there.wdf\r\n", 1_500_000))));

    [Theory, InlineData("map"), InlineData("client"), InlineData("close")]
    public Task Work_done_while_it_saves_is_not_lost(string leave) => WindowFixture.On("plain", async (b, _) =>
    {
        using var other = new TinyClient(TinyKind.Packed);
        string file = Path.Combine(b.Folder, "big.odmap");
        b.Answers.SavePlace = file;
        b.Block(1);
        int asked = 0;
        b.Answers.OnChoose = _ => Task.FromResult(asked++ == 0 ? 0 : 2); // Save, then Cancel
        var map = b.Map;
        if (leave == "map")
            b.PickMap("cave");
        else if (leave == "client")
        {
            b.Answers.Client = other.Folder;
            await b.Menu("Open a client folder…");
        }
        else
            b.Window.Close();
        await Until(() => b.Hint == "Saving…", "saving");
        b.Block(2);
        await Until(() => asked > 1 || b.View.Map != map, "the second question");
        if (asked > 1)
        {
            await b.Ready();
            Assert.Same(map, b.Map);
            Assert.True(b.State.Cells[2, 1].IsBlocked);
        }
        else // it was in time for the file
            Assert.True(MapProject.Open(file, () => false).Editor.State.Cells[2, 1].IsBlocked);
    }, Large);

    [Theory, InlineData("Delete"), InlineData("Place an exit here"), InlineData("Paste here")]
    public Task A_menu_goes_with_its_map(string entry) => WindowFixture.On("plain", async (b, _) =>
    {
        await b.Settled();
        b.Key(Key.V);
        b.Click(b.At(5, 5, TinyClient.TreeMiddle));
        b.Key(Key.C, Ctrl);
        b.Click(entry == "Delete" ? b.At(5, 5, TinyClient.TreeMiddle) : b.At(2, 13), MouseButton.Right);
        await Until(() => b.Entries.Length > 0, "the menu");
        var item = b.Entries.Single(e => (string)e.Header! == entry);
        b.PickMap("cave");
        await Until(() => b.View.Map?.Project.Info.Name == "cave", "the other map");
        await Until(() => b.Entries.Length == 0, "the menu to go");
        var before = b.State;
        item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent)); // a click that was on its way
        Assert.Same(before, b.State);
    });

    [Fact]
    public Task A_field_typed_in_while_another_map_loads() => WindowFixture.On("plain", async (b, _) =>
    {
        b.Answers.Choice = 2; // stay
        var map = b.Map;
        b.Key(Key.V);
        b.Click(b.At(5, 5, TinyClient.TreeMiddle));
        b.Window.UpdateLayout();
        b.PickMap("cave");
        var box = b.Field("Cell");
        box.Focus();
        box.Text = "7, 7";
        await b.Ready();
        Assert.Single(b.Answers.Asked);
        Assert.Same(map, b.Map);
        Assert.NotNull(b.Thing(7, 7));
        Assert.Null(b.Hint); // nothing is opened any more
    });

    [Fact]
    public Task Back_to_the_open_map_while_another_loads() => WindowFixture.On("plain", async (b, _) =>
    {
        var map = b.Map;
        b.PickMap("cave");
        b.PickMap("plain");
        await b.Ready();
        await Task.Delay(200);
        Assert.Same(map, b.Map);
        Assert.Null(b.Hint);
    });

    [Fact]
    public Task Windows_shuts_down_under_a_question() => Headless.Run(async () =>
    {
        var owner = Owner();
        var asked = Ask.Choose(owner, "Replace it?", "Replace it", "Cancel");
        // what Avalonia does then
        var core = typeof(Window).GetMethods(BindingFlags.Instance | BindingFlags.NonPublic).Single(m => m.Name == "CloseCore");
        core.Invoke(Child(owner), [WindowCloseReason.OSShutdown, false, .. core.GetParameters().Skip(2).Select(_ => (object?)false)]);
        Assert.Equal(-1, await End(asked));
        owner.Close();
    });

    [Fact]
    public Task Nothing_comes_up_after_closing() => Headless.Run(async () =>
    {
        using var client = new TinyClient(TinyKind.Json);
        Slow(client);
        using var folder = new TestFolder();
        using (var left = new Autosave(folder.In("autosave"))) // something to bring back
        {
            var project = MapProject.FromClient(client.Open(), "map/map/plain.dmap", 1002, 0, () => false);
            left.Watch(project);
            project.Editor.Apply("Block", s => CellEdits.Set(s, [(1, 1)], new(CellField.Blocked, 1)));
        }
        Assert.NotEmpty(Directory.EnumerateFiles(folder.In("autosave"), "*.odmap"));
        using (var b = new WindowFixture(client.Folder, folder.Path))
        {
            Assert.Null(b.View.Map);
            b.Window.Close();
            Assert.Equal("Closing…", b.Hint);
            await Until(() => !b.Window.IsVisible, "for the window to close");
            Assert.Empty(b.Answers.Asked);
        }
    });

    [Fact]
    public Task A_copy_takes_the_work_along_without_a_question() => WindowFixture.On("plain", async (b, _) =>
    {
        b.Block(1);
        b.Answers.OnCopyMap = _ => ("mine", 10000);
        b.Key(Key.N, Ctrl | Shift);
        await Until(() => b.View.Map?.Project.Info.Name == "mine", "the copy");
        await b.Ready();
        Assert.Equal(["copy"], b.Answers.Asked);
        Assert.True(b.State.Cells[1, 1].IsBlocked);
        Assert.True(b.Editor.Unsaved);
    });

    [Fact]
    public Task A_picture_in_use_shows_up_later() => Headless.Run(async () =>
    {
        using var client = new TinyClient(TinyKind.Json);
        WindowFixture b;
        using (File.Open(client.PathOf("data/house.tga"), FileMode.Open, FileAccess.Read, FileShare.None))
        {
            b = new WindowFixture(client.Folder);
            await b.Open("plain");
            Assert.NotEmpty(b.Map.Scene.Missing);
            Assert.True(b.Get<Button>("MissingButton").IsVisible);
        }
        using (b)
        {
            await Until(() => b.Map.Scene.Missing.Count == 0, "the picture");
            await Until(() => !b.Get<Button>("MissingButton").IsVisible, "the button to go");
        }
    });

    /// <summary>What the map of one client had is news in another client that has another map under that name.</summary>
    [Fact]
    public Task A_project_from_another_client_is_checked_whole() => Headless.Run(async () =>
    {
        using var home = new TinyClient(TinyKind.Json);
        using var away = new TinyClient(TinyKind.Packed);
        home.WriteMap("plain", ObjectEdits.Add(MapState.From(TinyClient.Map()), [new Exit(99, 99, 2)], out _).ToFile(), twin: false);
        using var folder = new TestFolder();
        string file = folder.In("plain.odmap");
        using (var b = new WindowFixture(home.Folder))
        {
            await b.Open("plain");
            b.Block(1);
            b.Answers.SavePlace = file;
            b.Key(Key.S, Ctrl);
            await Until(() => File.Exists(file), "the project");
            await b.Ready();
            b.Key(Key.F8);
            Assert.True((await b.Answers.Findings!).Single(f => f.Text.Contains("outside")).WasThere);
        }
        using (var b = new WindowFixture(away.Folder))
        {
            await Until(() => b.Get<ListBox>("MapList").ItemCount > 0, "the client");
            await b.Ready();
            b.Answers.Project = file;
            b.Key(Key.O, Ctrl);
            await Until(() => b.View.Map is not null, "the project");
            await b.Ready();
            b.Key(Key.F8);
            Assert.False((await b.Answers.Findings!).Single(f => f.Text.Contains("outside")).WasThere);
        }
    });
}
