using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using OpenDMap.App;
using OpenDMap.Editing;
using static OpenDMap.Tests.PanelHand;

namespace OpenDMap.Tests;

/// <summary>Panels put somewhere else with the mouse.</summary>
public sealed class PanelDragTests
{
    private const string Below = "  Bottom Textures+Library+Maps";

    [Fact]
    public Task Layers_goes_all_the_way_round() => WindowFixture.On("plain", (b, _) =>
    {
        b.Size(1400, 860);
        b.Block(3);
        int gone = 0;
        b.View.DetachedFromVisualTree += (_, _) => gone++;
        var (zoom, steps, undo) = (b.View.Zoom, b.Editor.Done, b.Editor.UndoName);
        var layers = PanelKind.Layers;

        Drop(b, Grip(b, layers), new(Map(b).Left + 20, 400));
        Assert.Equal("Left Layers  Right SmallMap / Properties / History" + Below, Area(b).Layout.ToString());
        var place = Place(b, Group(b, layers));
        Assert.Equal((new(44, 72), 307), (place.Position, place.Width));

        var browser = Place(b, Group(b, PanelKind.Library));
        Drop(b, Grip(b, layers), browser.Center + new Point(150, 30));
        Assert.Equal("Right SmallMap / Properties / History  Bottom Textures+Library+Maps / Layers", Area(b).Layout.ToString());

        var maps = Place(b, Tab(b, PanelKind.Maps));
        Drop(b, Grip(b, layers), maps.Center - new Point(5, 0));
        Assert.Equal("Right SmallMap / Properties / History  Bottom Textures+Library+Layers+Maps", Area(b).Layout.ToString());
        Assert.True(b.InFront(layers));

        var properties = Place(b, Group(b, PanelKind.Properties));
        Drop(b, Grip(b, layers), new(properties.Center.X, properties.Bottom + 60));
        Assert.Equal(Usual, Area(b).Layout.ToString());
        Assert.True(b.InFront(PanelKind.Maps));
        Assert.Equal((0, zoom, steps, undo), (gone, b.View.Zoom, b.Editor.Done, b.Editor.UndoName));
        return Task.CompletedTask;
    });

    [Fact]
    public Task The_browser_moves_as_a_whole_or_tab_by_tab() => WindowFixture.On("plain", (b, _) =>
    {
        b.Size(1400, 860);
        var properties = Place(b, Group(b, PanelKind.Properties));
        Drop(b, Free(b, PanelKind.Library), properties.TopLeft + new Point(150, 32));
        Assert.Equal("Right SmallMap / Textures+Library+Maps / Properties / Layers / History", Area(b).Layout.ToString());
        Assert.Equal(860 - 72 - 24, b.View.Bounds.Height);

        Drop(b, Grip(b, PanelKind.Library), new(600, Map(b).Bottom - 20));
        Assert.Equal("Right SmallMap / Textures+Maps / Properties / Layers / History  Bottom Library", Area(b).Layout.ToString());
        Assert.Equal(252, Group(b, PanelKind.Library).Bounds.Height);
        Assert.True(b.InFront(PanelKind.Library) && b.InFront(PanelKind.Maps));

        Drop(b, Grip(b, PanelKind.Maps), Place(b, Tab(b, PanelKind.Textures)).TopLeft + new Point(5, 14));
        Assert.Equal("Right SmallMap / Maps+Textures / Properties / Layers / History  Bottom Library", Area(b).Layout.ToString());
        return Task.CompletedTask;
    });

    /// <summary>One who throws a panel to the edge of the screen lands on the tools.</summary>
    [Fact]
    public Task The_tools_and_the_status_line_count_as_the_edge() => WindowFixture.On("plain", (b, _) =>
    {
        Drop(b, Free(b, PanelKind.Library), new(1, 400));
        Assert.StartsWith("Left Textures+Library+Maps  ", Area(b).Layout.ToString());
        Drop(b, Grip(b, PanelKind.Library), new(700, b.Window.Height - 3));
        Assert.EndsWith("  Bottom Library", Area(b).Layout.ToString());
        return Task.CompletedTask;
    });

    [Fact]
    public Task Nothing_changes_over_the_map_or_outside_or_with_Esc() => WindowFixture.On("plain", (b, _) =>
    {
        b.Key(Key.B);
        var (layout, state) = (Area(b).Layout, b.State);
        var middle = Map(b).Center;
        void Same()
        {
            Assert.False(Area(b).Drag.Active);
            Assert.Equal(1, Group(b, PanelKind.Layers).Head.Opacity);
            Assert.Same(layout, Area(b).Layout);
            Assert.Equal((ToolKind.Blocked, false), (b.Map.Tools.Kind, b.Map.Tools.Active));
            Assert.Same(state, b.State);
        }
        Drop(b, Grip(b, PanelKind.Layers), middle);
        Same();
        Drop(b, Grip(b, PanelKind.Layers), new(-30, 300));
        Same();
        Drop(b, Grip(b, PanelKind.Layers), new(700, 20)); // on the menu bar
        Same();

        var edge = new Point(Map(b).Left + 10, 300);
        Hold(b, Grip(b, PanelKind.Layers), edge);
        Assert.True(Area(b).Drag is { Active: true, IsPointerOver: true }); // or another control would choose the cursor
        Assert.Equal(0.5, Group(b, PanelKind.Layers).Head.Opacity);
        b.Key(Key.Escape);
        Same();
        b.Window.MouseMove(middle, RawInputModifiers.LeftMouseButton);
        b.Up(middle);
        Same();

        IPointer? pointer = null;
        Area(b).Drag.PointerMoved += (_, e) => pointer = e.Pointer;
        Hold(b, Grip(b, PanelKind.Layers), edge);
        pointer!.Capture(null);
        Same();
        b.Up(edge);
        Same();
        return Task.CompletedTask;
    });

    /// <summary>Also those that a list would take before the window gets them.</summary>
    [Fact]
    public Task Keys_do_nothing_while_something_is_dragged() => WindowFixture.On("plain", (b, _) =>
    {
        b.Key(Key.V);
        b.Editor.Selection = [b.State.Objects[0].Id];
        Dispatcher.UIThread.RunJobs(); // its fields push Layers down
        var (state, tool, maps) = (b.State, b.Map.Tools.Kind, b.Get<ListBox>("MapList"));
        var (side, edge) = (new Point(Map(b).Left + 10, 300), new Point(Map(b).Right, 300));
        foreach (var (from, to) in ((Point, Point)[])[(Grip(b, PanelKind.Layers), side), (edge, edge - new Point(50, 0))])
        {
            int map = maps.SelectedIndex;
            Hold(b, from, to);
            Assert.True(Area(b).IsDragging);
            foreach (var key in (Key[])[Key.Delete, Key.B, Key.F8, Key.LeftAlt])
                b.Key(key);
            b.Key(Key.F, RawInputModifiers.Alt);
            maps.ContainerFromIndex(map)!.Focus();
            b.Key(map == 0 ? Key.Down : Key.Up);
            Assert.Equal((state, tool, map, 1), (b.State, b.Map.Tools.Kind, maps.SelectedIndex, b.Editor.Selection.Count));
            Assert.Empty(b.Entries);
            Assert.True(Area(b).IsDragging);
            b.Key(Key.Escape);
            b.Up(to);
            Assert.Equal(Usual, Area(b).Layout.ToString());
            b.View.Focus();
        }
        b.Key(Key.Delete);
        Assert.NotSame(state, b.State);
        return Task.CompletedTask;
    });

    [Fact]
    public Task Another_layout_ends_a_drag() => WindowFixture.On("plain", (b, _) =>
    {
        Hold(b, Grip(b, PanelKind.Layers), new(Map(b).Left + 10, 300));
        b.Reveal(PanelKind.Library); // as an import does when it is done
        Assert.False(Area(b).Drag.Active);
        b.Up(new(Map(b).Left + 10, 300));
        Assert.Equal(Usual, Area(b).Layout.ToString());
        return Task.CompletedTask;
    });

    [Fact]
    public Task A_shaky_click_is_still_a_click() => WindowFixture.On("plain", (b, _) =>
    {
        var from = Grip(b, PanelKind.Layers);
        Drop(b, from, from + new Point(4, 0));
        Assert.False(b.InFront(PanelKind.Layers));
        Drop(b, from = Grip(b, PanelKind.Layers), from + new Point(0, 7));
        Assert.False(b.InFront(PanelKind.Layers));
        Assert.Equal(Usual, Area(b).Layout.ToString());
        return Task.CompletedTask;
    });

    [Fact]
    public Task Find_and_the_keys_after_a_move() => WindowFixture.On("plain", async (b, _) =>
    {
        b.Reveal(PanelKind.Library);
        b.Window.UpdateLayout();
        var find = b.Get<LibraryPanel>("Things").GetVisualDescendants().OfType<TextBox>().First();
        var at = Place(b, find).Center;
        Drop(b, at, new(Map(b).Left + 10, 300));
        Assert.Equal(Usual, Area(b).Layout.ToString());

        Hand.Type(b.Window, find, "tree");
        Drop(b, Grip(b, PanelKind.Library), new(Map(b).Left + 10, 300));
        Assert.StartsWith("Left Library", Area(b).Layout.ToString());
        Assert.Equal("tree", find.Text);
        b.Key(Key.B);
        Assert.Equal(ToolKind.Blocked, b.Map.Tools.Kind); // the map has the keys

        foreach (var kind in Enum.GetValues<PanelKind>().Where(k => k is not (PanelKind.Textures or PanelKind.Maps)))
        {
            bool open = b.InFront(kind);
            Fold(b, kind);
            Assert.Equal(!open, b.InFront(kind));
            Fold(b, kind);
        }
        await Close(b, PanelKind.Library);
        await b.Menu("Library");
        Assert.StartsWith("Left Library", Area(b).Layout.ToString());
        Assert.True(b.InFront(PanelKind.Library));
    });

    [Fact]
    public Task Panels_are_where_they_were_put_after_a_restart() => Headless.Run(async () =>
    {
        using var client = new TinyClient(TinyKind.Json);
        using var folder = new TestFolder();
        string layout;
        using (var b = new WindowFixture(client.Folder, folder.Path))
        {
            await b.Open("plain");
            Drop(b, Grip(b, PanelKind.Layers), new(Map(b).Left + 10, 300));
            layout = Area(b).Layout.ToString();
            await b.Close();
        }
        using (var b = new WindowFixture(client.Folder, folder.Path))
            Assert.Equal(("Left Layers  Right SmallMap / Properties / History" + Below, layout), (layout, Area(b).Layout.ToString()));
    });

    /// <summary>The small map takes its height from its width, but below the map it gets one.</summary>
    [Fact]
    public Task The_small_map_fits_below_the_map() => PaintWindow.With("mud", async (b, _) =>
    {
        double Shape() => b.Get<Image>("OverviewImage").Source is { } picture ? picture.Size.AspectRatio : 0;
        b.Size(1400, 860);
        await Until(() => Shape() > 0, "the small map");
        var all = OpenMap.Whole(b.Map.Scene);
        Assert.Equal((double)all.Width / all.Height, Shape(), 0.02); // at the side it has the shape of the map
        Drop(b, Grip(b, PanelKind.SmallMap), Place(b, Group(b, PanelKind.Library)).Center + new Point(200, 20));
        var (small, group) = (Place(b, b.Get<SmallMap>("Overview")), Place(b, Group(b, PanelKind.SmallMap)));
        Assert.True(group.Contains(small), $"{small} in {group}");
        await Until(() => Math.Abs(Shape() - small.Width / small.Height) < 0.05, "a picture of that shape");
        var before = b.View.Middle;
        b.Click(small.Center + new Point(20, 0));
        Assert.True(b.View.Middle.X > before.X);
    });
}
