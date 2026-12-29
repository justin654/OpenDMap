using System.Collections.Immutable;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Platform;
using Avalonia.Rendering.SceneGraph;
using Avalonia.Threading;
using Avalonia.VisualTree;
using OpenDMap.App;
using static OpenDMap.App.PanelKind;

namespace OpenDMap.Tests;

/// <summary>Where a panel lands, and what is marked before.</summary>
public sealed class DropSpotTests
{
    private static readonly Size All = new(1300, 760);

    /// <summary>Stands in for the map and counts how often it is drawn.</summary>
    private sealed class Drawn : Control
    {
        public int Times { get; private set; }
        public override void Render(DrawingContext context) => context.Custom(new Picture(this));

        private sealed record Picture(Drawn Of) : ICustomDrawOperation
        {
            public Rect Bounds => new(Of.Bounds.Size);
            public bool HitTest(Point p) => true;
            public bool Equals(ICustomDrawOperation? other) => false;
            public void Render(ImmediateDrawingContext context) => Of.Times++;
            public void Dispose() { }
        }
    }

    private static Task In(PanelLayout layout, Action<Window, PanelArea> test) => Headless.Run(() =>
    {
        var area = new PanelArea { Middle = new Drawn() };
        foreach (var kind in Enum.GetValues<PanelKind>())
            area.Panels.Add(new()
            {
                Kind = kind, Title = $"{kind}", Fits = kind <= Properties, Least = kind == PanelKind.SmallMap ? 0 : 110,
                Content = new Border { Height = kind <= Properties ? 150 : double.NaN },
            });
        area.Panels.Single(p => p.Kind == Layers).Tools = new Slider { Width = 90, Height = 24, Maximum = 100 };
        var window = new Window { Width = All.Width, Height = All.Height, Content = area };
        Show(area, layout);
        window.Show();
        window.UpdateLayout();
        test(window, area);
        window.Close();
        return Task.CompletedTask;
    });

    private static void Show(PanelArea area, PanelLayout layout)
    {
        area.Layout = layout;
        area.UpdateLayout();
    }

    private static PanelLayout Usual => UsualPanels.For(Workspace.Objects, 860);
    /// <summary>Two rows at the left, one of them with a folded group at its end, nothing at the right, two groups below.</summary>
    private static PanelLayout Mixed => Usual
        .Move([Layers], new(DropKind.Row, new(PanelSide.Left, 0, 0), 0))
        .Move([PanelKind.SmallMap], new(DropKind.Row, new(PanelSide.Left, 0, 0), 1))
        .Move([Properties], new(DropKind.Group, new(PanelSide.Left, 0, 0), 1))
        .Move([Maps], new(DropKind.Group, new(PanelSide.Bottom, 0, 0), 1)).SetOpen(new(PanelSide.Left, 0, 1), false).Close(History);

    private static Rect Place(PanelArea area, Visual part) => new(part.TranslatePoint(default, area)!.Value, part.Bounds.Size);
    private static PanelGroupView Group(PanelArea area, PanelKind kind) =>
        area.Rows.SelectMany(r => r.Views).Single(v => v.Tabs.Any(t => t.Kind == kind));

    /// <summary>Groups lie on whole units, marks don't.</summary>
    private static bool Near(Rect one, Rect other) =>
        Point.Distance(one.TopLeft, other.TopLeft) <= 1 && Point.Distance(one.BottomRight, other.BottomRight) <= 1;

    private static List<DropSpot> SpotsOf(PanelArea area, ImmutableArray<PanelKind> panels)
    {
        var spots = new HashSet<DropSpot>();
        for (double y = 3; y < All.Height; y += 9)
            for (double x = 3; x < All.Width; x += 17)
                if (DropSpots.At(area, panels, new(x, y)) is { } spot)
                    spots.Add(spot);
        return [.. spots];
    }

    /// <summary>Every panel and every group, let go all over the area.</summary>
    [Theory, InlineData(false), InlineData(true)]
    public Task Panels_land_where_the_mark_was(bool mixed) => In(mixed ? Mixed : Usual, (_, area) =>
    {
        var before = area.Layout;
        ImmutableArray<PanelKind>[] moved = [.. Enum.GetValues<PanelKind>().Select(kind => ImmutableArray.Create(kind)),
            .. area.Rows.SelectMany(r => r.Views).Where(v => !v.IsAlone).Select(v => v.Tabs.Select(t => t.Kind).ToImmutableArray())];
        var seen = new HashSet<DropKind>();
        foreach (var panels in moved)
            foreach (var spot in SpotsOf(area, panels))
            {
                seen.Add(spot.Drop.Kind);
                Show(area, before.Move(panels, spot.Drop));
                string what = $"{string.Join("+", panels)} by {spot}: {area.Layout}";
                Assert.NotEqual(before.ToString(), area.Layout.ToString());
                var row = area.Rows.Single(r => r.Views.Contains(Group(area, panels[0])));
                if (spot.Drop.Kind == DropKind.Row)
                    Assert.True(spot.Mark == row.Bounds, what);
                else if (spot.Bar == default)
                    Assert.True(Near(spot.Mark, Place(area, Group(area, panels[0]))), what);
                Assert.Equal(spot.Drop.At.Side, row.Side);
                Assert.True(new Rect(All).Contains(spot.Mark), what);
                Assert.True(spot.Mark is { Width: > 100, Height: > 25 } || spot.Mark == spot.Bar, what);
                Assert.Equal(spot.Drop.Kind == DropKind.Row || spot.Drop.Kind == DropKind.Group && row.Side == PanelSide.Bottom,
                    spot.Bar == default);
                Show(area, before);
            }
        Assert.Equal(3, seen.Count);
    });

    private static string? Land(PanelArea area, PanelKind kind, Point at) =>
        DropSpots.At(area, [kind], at) is { } spot ? area.Layout.Move([kind], spot.Drop).ToString() : null;

    [Fact]
    public Task Each_part_of_a_side_means_something_else() => In(Usual, (_, area) =>
    {
        Rect properties = Place(area, Group(area, Properties)), layers = Place(area, Group(area, Layers));
        const string last = " / History  Bottom Textures+Library+Maps", below = "  Bottom Textures+Library+Maps";
        Assert.Equal("Right SmallMap / Layers+Properties" + last, Land(area, Properties, new(layers.X + 100, layers.Y + 10)));
        Assert.Equal("Right SmallMap / Properties+Layers" + last, Land(area, Properties, new(layers.X + 30, layers.Y + 10)));
        Assert.Equal("Right SmallMap / Layers / Properties" + last, Land(area, Properties, new(layers.X + 100, layers.Bottom - 40)));
        Assert.Equal("Right SmallMap / Layers / Properties" + last, Land(area, Layers, new(layers.X + 100, properties.Y + 60)));
        Assert.Equal("Right Layers | SmallMap / Properties" + last, Land(area, Layers, new(layers.Right - 10, layers.Bottom - 40)));
        Assert.Equal("Right SmallMap / Properties / History | Layers" + below, Land(area, Layers, new(layers.X + 10, layers.Bottom - 40)));
        Assert.Equal("Left Layers  Right SmallMap / Properties" + last, Land(area, Layers, new(40, 300)));

        Assert.Null(Land(area, Layers, new(60, 300)));                                // over the map
        Assert.Null(Land(area, Layers, new(layers.X + 100, layers.Y + 10)));          // where it is
        Assert.Null(Land(area, Layers, new(layers.X + 5, layers.Y + 10)));            // on its chevron, though that is near the side
        Assert.Null(Land(area, Layers, new(layers.X + 100, properties.Bottom - 40))); // where it is too: below Properties
    });

    [Fact]
    public Task There_are_no_more_than_two_rows_at_a_side() => In(Mixed, (_, area) =>
    {
        Assert.Equal("Left Layers / Properties | SmallMap  Bottom Textures+Library / Maps", area.Layout.ToString());
        var inner = area.Rows.Last(r => r.Side == PanelSide.Left).Bounds;
        Assert.Equal("Left Layers / Properties | SmallMap / Maps  Bottom Textures+Library", Land(area, Maps, new(inner.Right - 10, 500)));
        Assert.Equal("Left SmallMap | Layers / Properties  Bottom Textures+Library / Maps", // it leaves its own row
            Land(area, PanelKind.SmallMap, new(10, 300)));
        var folded = Place(area, Group(area, Properties));
        Assert.Equal(new(0, All.Height - 28, 307, 28), folded);
        const string rest = " | SmallMap  Bottom Textures+Library";
        Assert.Equal("Left Layers / Maps / Properties" + rest, Land(area, Maps, new(100, folded.Y + 4)));
        Assert.Equal("Left Layers / Maps+Properties" + rest, Land(area, Maps, new(30, folded.Y + 14)));
        Assert.Equal("Left Layers / Properties / Maps" + rest, Land(area, Maps, new(100, folded.Y + 24)));
    });

    /// <summary>Six names in the width of a side stand in three lines.</summary>
    [Fact]
    public Task Tabs_in_several_lines_take_what_is_put_between_them() => In(Usual.Close(History), (_, area) =>
    {
        foreach (var kind in (PanelKind[])[Maps, Library, Textures, Layers])
            Show(area, area.Layout.Move([kind], new(DropKind.Tab, area.Layout.Find(PanelKind.SmallMap), 1)));
        Assert.Equal("Right SmallMap+Layers+Textures+Library+Maps / Properties", area.Layout.ToString());
        var tabs = Group(area, Maps).Tabs.ToDictionary(t => t.Kind, t => Place(area, t.Tab));
        Assert.True(tabs[Maps].Y > tabs[PanelKind.SmallMap].Bottom - 1);
        var fold = Group(area, Maps).Head.GetVisualDescendants().OfType<Button>().First();
        Assert.Equal(tabs[PanelKind.SmallMap].Center.Y, Place(area, fold).Center.Y, 1.0); // beside the first line
        var (at, front) = (tabs[Maps].Center, tabs[PanelKind.SmallMap].Center);
        Assert.Equal("Right SmallMap+Layers+Textures+Library+Properties+Maps", Land(area, Properties, at - new Point(5, 0)));
        Assert.Equal("Right SmallMap+Layers+Textures+Library+Maps+Properties", Land(area, Properties, new(All.Width - 5, at.Y)));
        Assert.Equal("Right Properties+SmallMap+Layers+Textures+Library+Maps", Land(area, Properties, front - new Point(5, 0)));
    });

    [Fact]
    public Task The_map_is_drawn_only_when_the_mark_changes() => In(Usual, (window, area) =>
    {
        var map = (Drawn)area.Middle!;
        void Move(Point to)
        {
            window.MouseMove(to, RawInputModifiers.LeftMouseButton);
            window.CaptureRenderedFrame()?.Dispose();
        }
        var from = Place(area, Group(area, Layers)).Position + new Point(60, 12);
        window.MouseMove(from);
        window.MouseDown(from, MouseButton.Left);
        Move(new(40, 300));
        Assert.True(area.Drag.Active);
        int before = map.Times;
        for (int i = 0; i < 20; i++)
            Move(new(40 - i, 300 + i));
        Assert.Equal(before, map.Times);
        Move(new(500, 300));
        Assert.True(map.Times > before);
        window.MouseUp(new(500, 300), MouseButton.Left);
        Assert.Equal(Usual.ToString(), area.Layout.ToString());
    });

    [Fact]
    public Task A_tool_in_a_header_is_no_handle() => In(Usual, (window, area) =>
    {
        var tool = (Slider)area.Panels.Single(p => p.Kind == Layers).Tools!;
        var from = Place(area, tool).TopLeft + new Point(8, 12);
        window.MouseMove(from);
        window.MouseDown(from, MouseButton.Left);
        window.MouseMove(from + new Point(30, 0), RawInputModifiers.LeftMouseButton);
        window.MouseMove(new(20, 300), RawInputModifiers.LeftMouseButton);
        Assert.False(area.Drag.Active);
        window.MouseUp(new(20, 300), MouseButton.Left);
        Assert.Equal(Usual.ToString(), area.Layout.ToString());
        Assert.True(Group(area, Layers).IsOpen);
    });
}
