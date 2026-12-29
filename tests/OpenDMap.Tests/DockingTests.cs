using System.Runtime.CompilerServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using OpenDMap.App;
using OpenDMap.Editing;
using static OpenDMap.Tests.PanelHand;

namespace OpenDMap.Tests;

/// <summary>The panels of the window, folded, closed and resized with the mouse.</summary>
public sealed class DockingTests
{
    [Fact]
    public Task Panels_fold_and_close_and_come_back() => WindowFixture.On("plain", async (b, _) =>
    {
        Assert.Equal(Usual, Area(b).Layout.ToString());
        b.Reveal(PanelKind.Library);
        b.Window.UpdateLayout();
        int gone = 0;
        b.View.DetachedFromVisualTree += (_, _) => gone++;
        var find = b.Get<LibraryPanel>("Things").GetVisualDescendants().OfType<TextBox>().First();
        Hand.Type(b.Window, find, "tree");
        foreach (var kind in Enum.GetValues<PanelKind>())
        {
            Hand.Click(b.Window, Tab(b, kind));
            if (!b.InFront(kind)) // it was open and alone, so the click has folded it
                Hand.Click(b.Window, Tab(b, kind));
            Assert.True(b.InFront(kind), $"{kind}");
            Fold(b, kind);
            Assert.False(b.InFront(kind));
            Assert.Equal(28, Group(b, kind).Bounds.Height);
            Hand.Click(b.Window, Tab(b, kind));
            Assert.True(b.InFront(kind));
            await Close(b, kind);
            Assert.Equal([kind], Area(b).Layout.Closed);
            await b.Menu(Area(b).Panels.Single(p => p.Kind == kind).Title);
            Assert.True(b.InFront(kind));
        }
        Assert.Equal(Usual, Area(b).Layout.ToString());
        Assert.Equal((0, "tree"), (gone, find.Text));
    });

    [Fact]
    public Task A_click_on_the_tab_in_front_changes_nothing() => WindowFixture.On("plain", (b, _) =>
    {
        var before = Area(b).Layout;
        Hand.Click(b.Window, Tab(b, PanelKind.Maps));
        Assert.Same(before, Area(b).Layout);
        return Task.CompletedTask;
    });

    [Fact]
    public Task The_window_menu_ticks_what_can_be_seen() => WindowFixture.On("plain", async (b, _) =>
    {
        await b.OpenMenu("Window");
        string[] Ticked() => [.. b.Entries.Where(e => e.IsChecked).Select(e => (string)e.Header!)];
        Assert.Equal(["Small map", "Properties", "Layers", "Maps"], Ticked());
        Hand.Click(b.Window, b.Entry("Layers"));
        Assert.Equal([PanelKind.Layers], Area(b).Layout.Closed);
        await b.Menu("Library");
        await b.OpenMenu("Window");
        Assert.Equal(["Small map", "Properties", "Library"], Ticked());
    });

    [Fact]
    public Task Edges_stop_at_their_limits() => WindowFixture.On("plain", (b, _) =>
    {
        b.Size(1700, 900);
        void Drag(Point from, double x, double y) => b.Drag(from, from + new Point(x, y));
        Point Side() => new(Map(b).Right, Map(b).Top + 50);
        Point Bottom() => new(Map(b).Left + 50, Map(b).Bottom);
        double[] Sizes() => [Area(b).Layout.Right[0].Size, Area(b).Layout.Bottom[0].Size];
        Drag(Side(), -60, 0);
        Drag(Bottom(), 0, -48);
        Assert.Equal([368, 300], Sizes());
        Assert.Equal((1700 - 44 - 368, 900 - 96 - 300), (b.View.Bounds.Width, b.View.Bounds.Height));
        Drag(Side(), -500, 0);
        Drag(Bottom(), 0, -700);
        Assert.Equal([600, 900 - 96 - 200], Sizes());
        Drag(Side(), 900, 0);
        Drag(Bottom(), 0, 500);
        Assert.Equal([220, 138], Sizes());

        double before = Group(b, PanelKind.Properties).Bounds.Height, whole = before + Group(b, PanelKind.Layers).Bounds.Height;
        Drag(Tab(b, PanelKind.Layers).TranslatePoint(new(60, 0), b.Window)!.Value, 0, 40);
        b.Window.UpdateLayout();
        Assert.Equal(before + 40, Group(b, PanelKind.Properties).Bounds.Height, 1.0);
        Assert.Equal(whole, Group(b, PanelKind.Properties).Bounds.Height + Group(b, PanelKind.Layers).Bounds.Height, 1.0);
        Assert.Null(Area(b).Layout.Right[0].Groups[0].Size);
        return Task.CompletedTask;
    });

    [Fact]
    public Task A_small_window_takes_room_and_gives_it_back() => WindowFixture.On("plain", (b, _) =>
    {
        b.Size(1400, 860);
        b.WideSides();
        var (layout, map) = (Area(b).Layout, Map(b));
        b.Size(920, 520);
        Assert.Equal((300, 200), (b.View.Bounds.Width, b.View.Bounds.Height));
        b.Size(1400, 860);
        Assert.Equal((layout, map), (Area(b).Layout, Map(b)));
        return Task.CompletedTask;
    });

    [Fact]
    public Task The_map_stays_under_the_mouse() => WindowFixture.On("plain", async (b, _) =>
    {
        b.View.CenterOn(b.State.Places.PixelWidth / 2, b.State.Places.PixelHeight / 2, 3);
        var (cell, at) = ((20, 20), b.At(20, 20));
        void Same()
        {
            var off = b.At(cell.Item1, cell.Item2) - at;
            Assert.True(Math.Abs(off.X) < 0.01 && Math.Abs(off.Y) < 0.01, $"{off}");
        }
        Fold(b, PanelKind.Library);
        Same();
        Fold(b, PanelKind.Library);
        Same();
        Area(b).Change(layout => layout.Move([PanelKind.Layers], new(DropKind.Row, new(PanelSide.Left, 0, 0), 0)));
        b.Window.UpdateLayout();
        Same();
        await Close(b, PanelKind.Layers);
        Same();
        b.Drag(new(Map(b).Right, 300), new(Map(b).Right - 80, 300));
        b.Window.UpdateLayout();
        Same();
    });

    [Fact]
    public Task Panels_keep_their_places_in_lists() => PaintWindow.With("blend", async (b, _) =>
    {
        b.Key(Key.T);
        await b.Texture("road000");
        b.Size(620, 760); // so that there is something to scroll
        var chosen = PaintWindow.Tool(b).Source;
        var scroll = b.Get<TexturePanel>("Textures").GetVisualDescendants().OfType<ListBox>().Single().Scroll!;
        scroll.Offset = new(0, 10);
        b.Window.UpdateLayout();
        Fold(b, PanelKind.Textures);
        Fold(b, PanelKind.Textures);
        await Close(b, PanelKind.Textures);
        await b.Menu("Textures");
        b.Window.UpdateLayout();
        Assert.Equal((new(0, 10), chosen), (scroll.Offset, PaintWindow.Tool(b).Source));
    });

    [Fact]
    public Task Headers_leave_the_keys_to_the_map() => WindowFixture.On("plain", async (b, _) =>
    {
        foreach (var kind in Enum.GetValues<PanelKind>())
        {
            Fold(b, kind);
            b.Key(Key.V);
            b.Key(Key.B);
            Assert.Equal(ToolKind.Blocked, b.Map.Tools.Kind);
            Fold(b, kind);
            b.Key(Key.V);
            Assert.Equal(ToolKind.Select, b.Map.Tools.Kind);
        }
        Hand.Type(b.Window, b.Get<MapPicker>("Maps").GetVisualDescendants().OfType<TextBox>().FirstOrDefault()
            ?? b.Get<LibraryPanel>("Things").GetVisualDescendants().OfType<TextBox>().First(), "b");
        Fold(b, PanelKind.Library);
        b.Key(Key.B);
        Assert.Equal(ToolKind.Blocked, b.Map.Tools.Kind); // the field with the keys is gone
        await Task.CompletedTask;
    });

    [Fact]
    public Task A_click_on_a_header_ends_typing() => WindowFixture.On("plain", (b, _) =>
    {
        foreach (var kind in (PanelKind[])[PanelKind.Layers, PanelKind.Maps]) // the click on Maps changes nothing else
        {
            Hand.Type(b.Window, b.Get<TextBox>("GoBox"), "5");
            Hand.Click(b.Window, Tab(b, kind));
            b.Key(Key.V);
            b.Key(Key.B);
            Assert.Equal((ToolKind.Blocked, "5"), (b.Map.Tools.Kind, b.Get<TextBox>("GoBox").Text));
        }
        return Task.CompletedTask;
    });

    [Fact]
    public Task Rows_that_are_gone_are_forgotten() => WindowFixture.On("plain", (b, _) =>
    {
        var gone = new List<WeakReference>();
        for (int i = 0; i < 40; i++)
            Move(i % 2 == 0);
        for (int i = 0; i < 3; i++)
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
            Dispatcher.UIThread.RunJobs();
        }
        Assert.InRange(gone.Count(row => row.IsAlive), 0, 20); // the last ones may still be about to be drawn
        return Task.CompletedTask;

        [MethodImpl(MethodImplOptions.NoInlining)]
        void Move(bool left)
        {
            gone.AddRange(Area(b).Rows.Where(r => r.Side != PanelSide.Bottom).Select(r => new WeakReference(r)));
            var to = left ? new PanelDrop(DropKind.Row, new(PanelSide.Left, 0, 0), 0) : new(DropKind.Group, new(PanelSide.Right, 0, 0), 2);
            Area(b).Change(layout => layout.Move([PanelKind.Layers], to));
            b.Window.CaptureRenderedFrame()?.Dispose();
        }
    });

    [Fact]
    public Task A_number_being_typed_is_taken_over() => WindowFixture.On("plain", (b, _) =>
    {
        var thing = b.State.Objects[0];
        b.Editor.Selection = [thing.Id];
        var field = b.Field(0);
        Hand.Type(b.Window, field, "7, 7");
        Fold(b, PanelKind.Properties);
        Assert.NotSame(thing.Thing, b.State.Objects.Single(p => p.Id == thing.Id).Thing);
        return Task.CompletedTask;
    });

    [Fact]
    public Task A_folded_browser_stays_folded() => WindowFixture.On("plain", (b, _) =>
    {
        Fold(b, PanelKind.Library);
        var size = b.View.Bounds.Size;
        foreach (var key in (Key[])[Key.T, Key.B, Key.P])
        {
            b.Key(key);
            b.Window.UpdateLayout();
            Assert.False(b.InFront(PanelKind.Library) || b.InFront(PanelKind.Textures));
            Assert.Equal(size, b.View.Bounds.Size);
        }
        return Task.CompletedTask;
    });

    [Fact]
    public Task Only_what_the_user_arranged_is_kept() => Headless.Run(async () =>
    {
        using var client = new TinyClient(TinyKind.Json);
        using var folder = new TestFolder();
        using (var b = new WindowFixture(client.Folder, folder.Path))
        {
            await b.Open("plain");
            Hand.Click(b.Window, Tab(b, PanelKind.Textures));
            Fold(b, PanelKind.SmallMap);
            b.Key(Key.P);
            Assert.True(b.InFront(PanelKind.Library));
            (b.Window.Position, b.Window.Width) = (new(90, 40), 1200);
            await b.Close();
        }
        using (var b = new WindowFixture(client.Folder, folder.Path))
        {
            Assert.True(b.InFront(PanelKind.Textures));
            Assert.False(b.InFront(PanelKind.SmallMap));
            Assert.Equal((new(90, 40), 1200), (b.Window.Position, b.Window.Width));
        }
        var settings = Settings.Load(Path.Combine(folder.Path, "settings.json"));
        (settings.X, settings.Y) = (-9000, 200); // that screen is gone
        File.Delete(Path.Combine(folder.Path, "panels.json"));
        settings.Height = 600;
        settings.Save();
        using (var b = new WindowFixture(client.Folder, folder.Path))
        {
            Assert.NotEqual(-9000, b.Window.Position.X);
            Assert.Equal(150, Area(b).Layout.Bottom[0].Size); // there isn't much room, so the panels begin small
            Assert.False(b.InFront(PanelKind.SmallMap));
        }
    });

    [Fact]
    public Task A_minimised_window_comes_back_as_it_was_before() => Headless.Run(async () =>
    {
        using var folder = new TestFolder();
        foreach (var state in (WindowState[])[WindowState.Maximized, WindowState.Normal])
        {
            using var b = new WindowFixture(null, folder.Path);
            b.Window.WindowState = state;
            b.Window.WindowState = WindowState.Minimized;
            await b.Close();
            Assert.Equal(state == WindowState.Maximized, Settings.Load(folder.In("settings.json")).Maximized);
        }
    });

    /// <summary>The panel comes to the front while the button is down, and that mustn't end the drag.</summary>
    [Fact]
    public Task The_first_drag_of_a_thing_moves_it() => WindowFixture.On("plain", (b, _) =>
    {
        Area(b).Change(layout => layout.Move([PanelKind.Layers], new(DropKind.Tab, new(PanelSide.Right, 0, 1), 1)));
        Assert.False(b.InFront(PanelKind.Properties));
        b.Key(Key.V);
        var thing = b.Thing(5, 5);
        var from = b.At(5, 5, TinyClient.TreeMiddle);
        b.Drag(from, from + new Point(64, 32));
        Assert.True(b.InFront(PanelKind.Properties));
        Assert.NotSame(thing.Thing, b.State.Objects.Single(p => p.Id == thing.Id).Thing);
        return Task.CompletedTask;
    });
}
