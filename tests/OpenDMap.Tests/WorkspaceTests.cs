using System.Collections.Immutable;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.VisualTree;
using OpenDMap.App;
using OpenDMap.Editing;
using OpenDMap.Rendering;
using static OpenDMap.Tests.Hand;
using static OpenDMap.Tests.PanelHand;

namespace OpenDMap.Tests;

/// <summary>The three arrangements of the panels, each with its tool, and the map alone.</summary>
public sealed class WorkspaceTests
{
    private static readonly string[] Buttons = ["PaintSpace", "ObjectsSpace", "CellsSpace"];

    private static string[] Lit(WindowFixture b) => [.. Buttons.Where(name => b.Get<ToggleButton>(name).IsChecked == true)];

    private static PanelKind[] Seen(WindowFixture b) => [.. Enum.GetValues<PanelKind>().Where(b.InFront)];

    [Theory, InlineData(860), InlineData(534)]
    public Task Each_has_its_panels_and_its_tool(int height) => WindowFixture.On("plain", (b, _) =>
    {
        b.Size(1400, height);
        b.Window.Workspaces.Show(height);
        PanelKind[] always = height > 780 ? [PanelKind.SmallMap, PanelKind.Layers, PanelKind.History] : [PanelKind.Layers];
        foreach (var (key, button, tool, more) in ((Key, string, ToolKind, PanelKind[])[])[
            (Key.D1, "PaintSpace", ToolKind.Paint, [PanelKind.Textures]),
            (Key.D2, "ObjectsSpace", ToolKind.Select, [PanelKind.Properties, PanelKind.Library]),
            (Key.D3, "CellsSpace", ToolKind.Blocked, [])])
            foreach (bool byKey in (bool[])[true, false])
            {
                if (byKey)
                    b.Key(key, Ctrl);
                else
                    b.Press(button);
                Assert.Equal((tool, button), (b.Map.Tools.Kind, Assert.Single(Lit(b))));
                Assert.Equal([.. always.Concat(more).Order()], Seen(b));
            }
        return Task.CompletedTask;
    });

    [Theory, InlineData(1920, 1000), InlineData(1400, 860)]
    public Task All_layers_are_in_view_and_stay_where_they_are(int width, int height) => WindowFixture.On("plain", (b, _) =>
    {
        b.Size(width, height);
        b.Window.Workspaces.Show(height);
        var list = b.Get<LayerPanel>("LayerPanel").Children.OfType<ScrollViewer>().Single();
        foreach (string space in Buttons)
        {
            b.Press(space);
            b.Window.UpdateLayout();
            Assert.True(list.Extent.Height <= list.Viewport.Height, $"{space}: {list.Viewport.Height} of {list.Extent.Height}");
        }
        b.Press("ObjectsSpace");
        b.Size(1093, 534);
        b.Window.Workspaces.Show(534);
        b.Window.UpdateLayout();
        var before = list.Offset;
        foreach (var thing in (Placed[])[b.State.Exits[0], b.State.Objects[0]])
        {
            b.Editor.Selection = [thing.Id];
            b.Window.UpdateLayout();
            Assert.Equal(before, list.Offset);
        }
        return Task.CompletedTask;
    });

    [Theory, InlineData(false), InlineData(true)]
    public Task It_follows_the_tool_and_the_map_keeps_its_size(bool folded) => WindowFixture.On("plain", (b, _) =>
    {
        if (folded)
            b.Key(Key.F9);
        var size = b.View.Bounds.Size;
        foreach (var (key, button, front) in ((Key, string, PanelKind)[])[
            (Key.W, "PaintSpace", PanelKind.Textures), (Key.H, "PaintSpace", PanelKind.Textures),
            (Key.B, "CellsSpace", PanelKind.Textures), (Key.V, "ObjectsSpace", PanelKind.Library),
            (Key.T, "PaintSpace", PanelKind.Textures), (Key.P, "ObjectsSpace", PanelKind.Library)])
        {
            b.Key(key);
            b.Window.UpdateLayout();
            Assert.Equal((size, button), (b.View.Bounds.Size, Assert.Single(Lit(b))));
            Assert.Equal(!folded, b.InFront(front));
        }
        b.Key(Key.F11);
        b.Key(Key.W);
        Assert.True(b.Window.Workspaces.OnlyMap);
        return Task.CompletedTask;
    });

    [Fact]
    public Task Panels_that_were_moved_stay_when_a_tool_is_taken() => WindowFixture.On("plain", (b, _) =>
    {
        Area(b).Change(layout => layout.Move([PanelKind.Layers], new(DropKind.Row, new(PanelSide.Left, 0, 0), 0)));
        foreach (var key in (Key[])[Key.W, Key.B, Key.V])
        {
            b.Key(key);
            Assert.StartsWith("Left Layers", Area(b).Layout.ToString());
        }
        return Task.CompletedTask;
    });

    [Fact]
    public Task Moved_panels_come_along_but_each_has_its_own_in_front() => WindowFixture.On("plain", async (b, _) =>
    {
        b.Press("PaintSpace");
        await Close(b, PanelKind.Library);
        b.Key(Key.V);
        Assert.True(b.InFront(PanelKind.Library) && b.InFront(PanelKind.Properties));
        b.Key(Key.T);
        Assert.False(b.InFront(PanelKind.Properties));
    });

    [Fact]
    public Task A_reset_is_not_undone_by_a_tool() => WindowFixture.On("plain", async (b, _) =>
    {
        Area(b).Change(layout => layout.Move([PanelKind.Layers], new(DropKind.Row, new(PanelSide.Left, 0, 0), 0)));
        b.Key(Key.T);
        b.Key(Key.V);
        await b.Menu("Reset workspace");
        b.Key(Key.T);
        Assert.StartsWith("Left Layers", Area(b).Layout.ToString());
        b.Key(Key.V);
        Assert.Equal(Usual, Area(b).Layout.ToString());
    });

    [Fact]
    public Task What_is_picked_from_stays_in_front() => WindowFixture.On("plain", async (b, _) =>
    {
        Click(b.Window, Tab(b, PanelKind.Textures));
        b.Press("PaintSpace");
        Click(b.Window, Tab(b, PanelKind.Library));
        b.Window.UpdateLayout();
        await b.Pick("Tree");
        Assert.Equal((ToolKind.Place, "ObjectsSpace"), (b.Map.Tools.Kind, Assert.Single(Lit(b))));
        Assert.True(b.InFront(PanelKind.Library));
    });

    [Fact]
    public Task The_map_keeps_its_size_where_the_panels_below_differ() => WindowFixture.On("plain", (b, _) =>
    {
        b.Key(Key.T);
        Area(b).Change(layout => layout.SetSize(PanelSide.Bottom, 0, 180));
        b.Key(Key.V);
        Area(b).Change(layout => layout.SetSize(PanelSide.Bottom, 0, 300));
        b.Window.UpdateLayout();
        var size = b.View.Bounds.Size;
        foreach (var key in (Key[])[Key.T, Key.B, Key.V])
        {
            b.Key(key);
            b.Window.UpdateLayout();
            Assert.Equal(size, b.View.Bounds.Size);
        }
        return Task.CompletedTask;
    });

    [Fact]
    public Task A_row_of_the_layers_stays_below_the_mouse() => WindowFixture.On("plain", (b, _) =>
    {
        b.Window.UpdateLayout();
        var row = b.Get<LayerPanel>("LayerPanel").GetVisualDescendants().OfType<LayerRow>().Single(r => r.Text == "Blocked");
        double top = Place(b, row).Y;
        Click(b.Window, row);
        b.Window.UpdateLayout();
        Assert.Equal((ToolKind.Blocked, "CellsSpace", top), (b.Map.Tools.Kind, Assert.Single(Lit(b)), Place(b, row).Y));
        return Task.CompletedTask;
    });

    [Fact]
    public Task Each_gives_back_the_last_tool_of_its_own() => WindowFixture.On("plain", async (b, _) =>
    {
        b.Key(Key.H);
        b.Key(Key.E);
        b.Press("PaintSpace");
        Assert.Equal(ToolKind.Paint, b.Map.Tools.Kind);
        b.Press("CellsSpace");
        Assert.Equal(ToolKind.Heights, b.Map.Tools.Kind);
        b.Press("ObjectsSpace");
        Assert.Equal(ToolKind.View, b.Map.Tools.Kind);
        b.Reveal(PanelKind.Library);
        await b.Pick("Tree");
        Assert.Equal(ToolKind.Place, b.Map.Tools.Kind);
        b.Press("PaintSpace");
        b.Press("ObjectsSpace");
        Assert.Equal(ToolKind.Select, b.Map.Tools.Kind); // there is nothing in the hand to place
    });

    [Fact]
    public Task The_lit_one_takes_its_tool_and_leaves_the_panels() => WindowFixture.On("plain", async (b, _) =>
    {
        b.Press("CellsSpace");
        b.Key(Key.F9);
        b.Key(Key.F11);
        foreach (string map in (string[])["cave", "old"])
        {
            await b.Open(map);
            Assert.Equal(ToolKind.View, b.Map.Tools.Kind);
            var before = Area(b).Layout;
            b.Press("CellsSpace");
            Assert.Equal((ToolKind.Blocked, "CellsSpace"), (b.Map.Tools.Kind, Assert.Single(Lit(b))));
            Assert.Same(before, Area(b).Layout);
        }
    });

    [Fact]
    public Task What_the_program_brought_to_the_front_is_gone_afterwards() => WindowFixture.On("plain", async (b, _) =>
    {
        b.Press("PaintSpace");
        b.Press("ObjectsSpace");
        Assert.True(b.InFront(PanelKind.Library));
        b.Key(Key.T);
        Assert.True(b.InFront(PanelKind.Textures));
        b.Press("PaintSpace");
        b.Press("ObjectsSpace");
        Assert.True(b.InFront(PanelKind.Library));
        b.Press("CellsSpace");
        b.Reveal(PanelKind.Maps);
        b.Press("PaintSpace");
        b.Press("CellsSpace");
        Assert.Equal(28, Group(b, PanelKind.Maps).Bounds.Height);
        await Task.CompletedTask;
    });

    [Fact]
    public Task Each_keeps_what_the_user_made_of_it() => Headless.Run(async () =>
    {
        using var client = new TinyClient(TinyKind.Json);
        using var folder = new TestFolder();
        using (var b = new WindowFixture(client.Folder, folder.Path))
        {
            await b.Open("plain");
            Assert.Equal("ObjectsSpace", Assert.Single(Lit(b)));
            b.Press("PaintSpace");
            await Close(b, PanelKind.History);
            b.Press("CellsSpace");
            Fold(b, PanelKind.Layers);
            await b.Close();
        }
        using (var b = new WindowFixture(client.Folder, folder.Path))
        {
            await b.Open("plain");
            Assert.Equal(("CellsSpace", ToolKind.View), (Assert.Single(Lit(b)), b.Map.Tools.Kind));
            Assert.True(b.InFront(PanelKind.Maps)); // for the client that was opened
            b.Press("PaintSpace");
            Assert.Equal([PanelKind.History], Area(b).Layout.Closed);
            Assert.True(b.InFront(PanelKind.Layers));
            b.Press("CellsSpace");
            Assert.Equal([PanelKind.SmallMap, PanelKind.History], Seen(b));
            await b.Menu("Reset workspace");
            Assert.Equal([PanelKind.SmallMap, PanelKind.Layers, PanelKind.History], Seen(b));
            b.Press("PaintSpace");
            Assert.Equal([PanelKind.History], Area(b).Layout.Closed); // only the one that was shown
            b.Press("ObjectsSpace");
            Assert.Equal(Usual, Area(b).Layout.ToString());
        }
    });

    [Fact]
    public Task One_that_was_not_changed_fits_the_height_of_the_window() => WindowFixture.On("plain", async (b, _) =>
    {
        b.Press("PaintSpace");
        await Close(b, PanelKind.Maps);
        b.Size(1366, 688);
        Assert.Equal(UsualPanels.BottomHeight, Area(b).Layout.Bottom[0].Size);
        b.Press("ObjectsSpace");
        Assert.Equal(UsualPanels.LowBottomHeight, Area(b).Layout.Bottom[0].Size);
        Assert.EndsWith("Layers+History  Bottom Textures+Library+Maps", Area(b).Layout.ToString());
        b.Size(1920, 1000);
        b.Press("PaintSpace");
        b.Press("ObjectsSpace");
        Assert.Equal(Usual, Area(b).Layout.ToString());
    });

    [Fact]
    public Task Nothing_else_changes() => WindowFixture.On("plain", (b, _) =>
    {
        b.Reveal(PanelKind.Library);
        var find = b.Get<LibraryPanel>("Things").Tools.Search;
        Hand.Type(b.Window, find, "tree");
        b.Get<CheckBox>("GridBox").IsChecked = true;
        b.Press("SelectButton");
        b.Editor.Selection = [b.State.Objects[0].Id];
        var (at, zoom) = (b.At(12, 12), b.View.Zoom);
        var before = (b.State, b.Editor.Selection, b.Editor.UndoName, find.Text, b.Window.Layers.Wanted);
        foreach (string button in (string[])["PaintSpace", "CellsSpace", "ObjectsSpace"])
        {
            b.Press(button);
            b.Window.UpdateLayout();
            Assert.Equal(zoom, b.View.Zoom);
            Assert.True(Avalonia.Point.Distance(at, b.At(12, 12)) < 0.01, $"{at} is now {b.At(12, 12)}");
        }
        Assert.Equal(before, (b.State, b.Editor.Selection, b.Editor.UndoName, find.Text, b.Window.Layers.Wanted));
        Assert.True(b.Window.Layers.On.HasFlag(MapLayers.Grid) && !b.Window.Layers.On.HasFlag(MapLayers.Blocked));
        return Task.CompletedTask;
    });

    [Fact]
    public Task Without_a_map_only_the_panels_change() => Headless.Run(async () =>
    {
        using var b = new WindowFixture(null);
        await b.Ready();
        b.Press("PaintSpace");
        Assert.Equal(("PaintSpace", true), (Assert.Single(Lit(b)), b.InFront(PanelKind.Textures)));
        Assert.False(b.Get<ToggleButton>("PaintButton").IsChecked);
        Assert.Null(b.Hint);
    });

    [Fact]
    public Task While_something_slow_runs_only_the_panels_change() => PaintWindow.With("mud", async (b, _) =>
    {
        using var go = new ManualResetEventSlim();
        b.Press("ObjectsSpace");
        var work = b.Get<SlowWork>("Slow").Change(b.Map, "Slow", (s, _, stop) =>
        {
            go.Wait(stop);
            return CellEdits.Set(s, [(2, 2)], new(CellField.Blocked, 1));
        });
        b.Press("PaintSpace");
        Assert.Equal((ToolKind.Select, true), (b.Map.Tools.Kind, b.InFront(PanelKind.Textures)));
        go.Set();
        Assert.True(await work);
        Assert.Equal("Slow", b.Editor.UndoName);
        b.Press("PaintSpace");
        Assert.Equal(ToolKind.Paint, b.Map.Tools.Kind);
    });

    [Fact]
    public Task The_browser_folds_and_opens_by_key() => WindowFixture.On("plain", async (b, _) =>
    {
        double high = Map(b).Height;
        b.Key(Key.F9);
        b.Window.UpdateLayout();
        Assert.Equal(high + UsualPanels.BottomHeight - 28, Map(b).Height);
        b.Key(Key.F9);
        b.Window.UpdateLayout();
        Assert.Equal((high, true), (Map(b).Height, b.InFront(PanelKind.Maps)));
        foreach (var kind in (PanelKind[])[PanelKind.Maps, PanelKind.Library, PanelKind.Textures])
            await Close(b, kind);
        var before = Area(b).Layout;
        b.Key(Key.F9);
        Assert.Equal("Nothing below", b.Hint);
        Assert.Same(before, Area(b).Layout);
    });

    [Fact]
    public Task The_map_alone_stays_so_until_something_opens_a_panel() => WindowFixture.On("plain", async (b, _) =>
    {
        b.Press("PaintSpace");
        var (layout, map) = (Area(b).Layout, Map(b));
        Alone();
        foreach (var key in (Key[])[Key.T, Key.P, Key.V])
        {
            b.Key(key);
            Assert.True(b.Window.Workspaces.OnlyMap);
        }
        b.Editor.Selection = [b.State.Objects[0].Id];
        Assert.True(b.Window.Workspaces.OnlyMap);
        b.Editor.Selection = [];
        b.Key(Key.F11);
        b.Window.UpdateLayout();
        Assert.Equal((layout.ToString(), map), (Area(b).Layout.ToString(), Map(b)));

        await Opens(PanelKind.Maps, () => Do(() => b.Key(Key.F, Ctrl)));
        await Opens(PanelKind.History, () => Do(() => b.Key(Key.H, Ctrl)));
        await Opens(PanelKind.Properties, () => Do(() => b.Press("SizeButton")));
        await Opens(PanelKind.Library, () => b.Menu("Library"));
        await Opens(PanelKind.Library, () => Do(() => b.Key(Key.F9)));
        await Opens(PanelKind.Textures, () => Do(() => b.Key(Key.D3, Ctrl)), folded: true);

        void Alone()
        {
            b.Key(Key.F11);
            b.Window.UpdateLayout();
            Assert.Equal((b.Window.ClientSize.Width - 44, b.Window.ClientSize.Height - 96), (Map(b).Width, Map(b).Height));
            Assert.Empty(Seen(b));
            Assert.True(b.View.IsFocused);
        }
        static Task Do(Action act)
        {
            act();
            return Task.CompletedTask;
        }
        async Task Opens(PanelKind kind, Func<Task> act, bool folded = false)
        {
            Alone();
            await act();
            Assert.False(b.Window.Workspaces.OnlyMap);
            Assert.Equal(!folded, b.InFront(kind));
        }
    });

    [Fact]
    public Task An_import_shows_its_panel_and_the_map_alone_is_not_kept() => PaintWindow.With("blend", async (b, _) =>
    {
        b.Key(Key.F11);
        string picture = PaintWindow.Picture(b, "snow", 64, 64, (_, _) => 0xFFE0E8F0);
        await PaintWindow.Import(b, "Object", picture);
        Assert.True(b.InFront(PanelKind.Library));
        b.Key(Key.F11);
        b.Window.Workspaces.Save();
        Assert.All(PanelFile.Load(Path.Combine(b.Folder, "panels.json")).Kept.Values, layout => Assert.Empty(layout.Closed));
    });
}
